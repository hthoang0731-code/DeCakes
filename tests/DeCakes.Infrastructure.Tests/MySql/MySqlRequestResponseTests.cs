using DeCakes.Application.BakeryWorkspace;
using DeCakes.Application.DesignRequests;
using DeCakes.Application.Orders;
using DeCakes.Application.Quotes;
using DeCakes.Domain.BakeryWorkspace;
using DeCakes.Domain.DesignRequests;
using DeCakes.Infrastructure.BakeryWorkspace;
using DeCakes.Infrastructure.DesignRequests;
using DeCakes.Infrastructure.Orders;
using DeCakes.Infrastructure.Quotes;

namespace DeCakes.Infrastructure.Tests.MySql;

/// <summary>
/// Khách hủy, tiệm từ chối, ghi nhận đã xem và yêu cầu quá hạn (V008) trên MySQL 8.4 kiểm thử, gồm các cặp thao tác đồng thời.
/// Bị bỏ qua khi chưa cấu hình DECAKES_TEST_MYSQL_ADMIN. Không dùng Aiven.
/// </summary>
[Collection(MySqlCollection.Name)]
public class MySqlRequestResponseTests(MySqlTestDatabase database)
{
    private static CancellationToken Ct => CancellationToken.None;
    private MySqlDesignRequestStore Requests => new(database.Factory);
    private MySqlBakeryWorkspaceStore Workspace => new(database.Factory);
    private MySqlQuoteStore Quotes => new(database.Factory);
    private static readonly OrderContact Contact = new OrderContact("Người nhận", "0901 234 567");
    private MySqlOrderStore Orders => new(database.Factory);

    private sealed record Scene(long Customer, long Owner, long Bakery, long Request);

    private static QuoteValues QuoteContent() =>
        new(700_000m, "20 cm", 10, "Vani", "Hoa", null, null, DateTime.UtcNow.AddDays(10), DateTime.UtcNow.AddDays(2), null);

    private Task<long> UserAsync(string role) => database.AdminExecuteAsync(
        "INSERT INTO users(email,full_name,system_role,status) VALUES (@email,'Nguyễn Khách',@role,'active')",
        ("@email", Guid.NewGuid().ToString("N") + "@example.com"), ("@role", role));

    private async Task<(long Bakery, long Owner)> BakeryAsync()
    {
        var owner = await UserAsync("bakery");
        var bakery = await database.SeedBakeryAsync("Tiệm " + Guid.NewGuid().ToString("N"));
        await database.AdminExecuteAsync(
            "INSERT INTO bakery_members(bakery_id,user_id,member_role) VALUES (@b,@u,'owner')", ("@b", bakery), ("@u", owner));
        await database.GrantAccessAsync(bakery);
        return (bakery, owner);
    }

    private async Task<long> SentAsync(long customer, params long[] bakeries)
    {
        var request = await Requests.CreateDraftAsync(customer, new DesignRequestValues("Bánh", "Hoa trang trí", null,
            1_000_000m, "20 cm", 10, "Vani", null, DateTime.UtcNow.AddDays(7), null), Ct);
        foreach (var bakery in bakeries)
            Assert.Equal(SendToBakeryOutcome.Sent, await Requests.SendToBakeryAsync(request, customer, bakery, Ct));
        return request;
    }

    private async Task<Scene> SceneAsync()
    {
        var customer = await UserAsync("customer");
        var (bakery, owner) = await BakeryAsync();
        return new Scene(customer, owner, bakery, await SentAsync(customer, bakery));
    }

    private async Task<long> QuoteAsync(Scene s, long? bakery = null, long? owner = null)
    {
        var result = await Quotes.CreateAsync(owner ?? s.Owner, bakery ?? s.Bakery, s.Request, QuoteContent(), Ct);
        Assert.Equal(QuoteWriteOutcome.Saved, result.Outcome);
        return result.QuoteId!.Value;
    }

    // created_at lùi theo để giữ chk_design_requests_pickup.
    private Task PickupPassedAsync(long request) => database.AdminExecuteAsync(
        "UPDATE design_requests SET created_at = UTC_TIMESTAMP(3) - INTERVAL 1 DAY, pickup_at = UTC_TIMESTAMP(3) - INTERVAL 1 SECOND WHERE id = @r",
        ("@r", request));

    private async Task<string?> StatusAsync(string table, long id) =>
        (string?)await database.AdminScalarAsync($"SELECT status FROM {table} WHERE id = @id", ("@id", id));

    private async Task<string?> SendStatusAsync(Scene s) => (string?)await database.AdminScalarAsync(
        "SELECT status FROM request_bakeries WHERE design_request_id = @r AND bakery_id = @b", ("@r", s.Request), ("@b", s.Bakery));

    private async Task<long> CountAsync(string sql, long request) =>
        Convert.ToInt64(await database.AdminScalarAsync(sql, ("@r", request)));

    private async Task<string> OutcomeAsync(long owner, long bakery, long request) =>
        (await Workspace.FindInboxRequestAsync(owner, bakery, request, Ct))!.Outcome;

    // ---------- Khách hủy ----------

    [MySqlFact]
    public async Task Cancel_closes_every_open_quote_and_blocks_all_later_writes()
    {
        var s = await SceneAsync();
        var (otherBakery, otherOwner) = await BakeryAsync();
        Assert.Equal(SendToBakeryOutcome.Sent, await Requests.SendToBakeryAsync(s.Request, s.Customer, otherBakery, Ct));
        var quote = await QuoteAsync(s);
        var otherQuote = await QuoteAsync(s, otherBakery, otherOwner);

        Assert.Equal(CancelRequestOutcome.RequestNotFound, await Requests.CancelAsync(s.Request, await UserAsync("customer"), null, Ct));
        Assert.Equal(CancelRequestOutcome.RequestNotFound, await Requests.CancelAsync(long.MaxValue, s.Customer, null, Ct));
        Assert.Equal("open", await StatusAsync("design_requests", s.Request));

        Assert.Equal(CancelRequestOutcome.Cancelled, await Requests.CancelAsync(s.Request, s.Customer, "Đổi ngày 🎂", Ct));

        var request = (await Requests.FindForCustomerAsync(s.Request, s.Customer, Ct))!;
        Assert.Equal((DesignRequestStatuses.Cancelled, "Đổi ngày 🎂"), (request.Status, request.CancelReason));
        Assert.Equal(DateTimeKind.Utc, request.CancelledAt!.Value.Kind);
        Assert.Equal("not_selected", await StatusAsync("quotes", quote));
        Assert.Equal("not_selected", await StatusAsync("quotes", otherQuote));

        var inbox = (await Workspace.FindInboxRequestAsync(s.Owner, s.Bakery, s.Request, Ct))!;
        Assert.Equal((BakeryRequestOutcomes.CustomerCancelled, "Đổi ngày 🎂", "Nguyễn Khách"), (inbox.Outcome, inbox.CancelReason, inbox.CustomerName));

        Assert.Equal(CancelRequestOutcome.RequestNotOpen, await Requests.CancelAsync(s.Request, s.Customer, null, Ct));
        Assert.Equal(QuoteWriteOutcome.RequestNotOpen, (await Quotes.CreateAsync(s.Owner, s.Bakery, s.Request, QuoteContent(), Ct)).Outcome);
        Assert.Equal(OrderWriteOutcome.RequestNotOpen, (await Orders.AcceptAsync(s.Customer, s.Request, quote, Contact, Ct)).Outcome);
        Assert.Equal(RespondRequestOutcome.RequestNotOpen, await Workspace.DeclineAsync(s.Owner, s.Bakery, s.Request, "Bận", Ct));
    }

    [MySqlFact]
    public async Task Cancel_accepts_drafts_without_reason_but_not_ordered_requests()
    {
        var s = await SceneAsync();
        var draft = await SentAsync(s.Customer);
        Assert.Equal(CancelRequestOutcome.Cancelled, await Requests.CancelAsync(draft, s.Customer, null, Ct));
        Assert.Null((await Requests.FindForCustomerAsync(draft, s.Customer, Ct))!.CancelReason);

        var accepted = await Orders.AcceptAsync(s.Customer, s.Request, await QuoteAsync(s), Contact, Ct);
        Assert.Equal(OrderWriteOutcome.Saved, accepted.Outcome);
        Assert.Equal(CancelRequestOutcome.RequestNotOpen, await Requests.CancelAsync(s.Request, s.Customer, "Đổi ý", Ct));
        Assert.Equal("ordered", await StatusAsync("design_requests", s.Request));
    }

    // ---------- Tiệm từ chối, đã xem ----------

    [MySqlFact]
    public async Task Decline_is_final_needs_the_quote_withdrawn_first_and_works_without_a_subscription()
    {
        var s = await SceneAsync();
        var quote = await QuoteAsync(s);
        Assert.Equal(RespondRequestOutcome.QuoteMustBeWithdrawn, await Workspace.DeclineAsync(s.Owner, s.Bakery, s.Request, "Bận", Ct));
        Assert.Equal(QuoteWriteOutcome.Saved, (await Quotes.WithdrawAsync(s.Owner, s.Bakery, s.Request, quote, "Đổi lịch", Ct)).Outcome);

        // Hết gói và bị đình chỉ vẫn từ chối được để khách không phải chờ.
        await database.AdminExecuteAsync("UPDATE bakeries SET profile_status = 'suspended' WHERE id = @b", ("@b", s.Bakery));
        Assert.Equal(RespondRequestOutcome.Saved, await Workspace.DeclineAsync(s.Owner, s.Bakery, s.Request, "Kín lịch", Ct));
        await database.AdminExecuteAsync("UPDATE bakeries SET profile_status = 'active' WHERE id = @b", ("@b", s.Bakery));

        var row = Assert.Single((await Requests.ListBakeriesAsync(s.Request, s.Customer, Ct))!);
        Assert.Equal((RequestBakeryStatuses.Declined, "Kín lịch"), (row.Status, row.DeclineReason));
        Assert.NotNull(row.RespondedAt);
        Assert.Equal("open", await StatusAsync("design_requests", s.Request));
        Assert.Equal(RespondRequestOutcome.AlreadyDeclined, await Workspace.DeclineAsync(s.Owner, s.Bakery, s.Request, "Lần hai", Ct));
        Assert.Equal(QuoteWriteOutcome.RequestDeclined, (await Quotes.CreateAsync(s.Owner, s.Bakery, s.Request, QuoteContent(), Ct)).Outcome);
    }

    [MySqlFact]
    public async Task Respond_is_limited_to_active_members_and_requests_sent_to_that_bakery()
    {
        var s = await SceneAsync();
        var (otherBakery, otherOwner) = await BakeryAsync();
        var staff = await UserAsync("bakery");
        await database.AdminExecuteAsync(
            "INSERT INTO bakery_members(bakery_id,user_id,member_role,status) VALUES (@b,@u,'staff','removed')", ("@b", s.Bakery), ("@u", staff));

        foreach (var outsider in new[] { otherOwner, staff, s.Customer })
        {
            Assert.Equal(RespondRequestOutcome.BakeryNotFound, await Workspace.DeclineAsync(outsider, s.Bakery, s.Request, "x", Ct));
            await Workspace.MarkViewedAsync(outsider, s.Bakery, s.Request, Ct);
        }

        Assert.Equal(RespondRequestOutcome.RequestNotFound, await Workspace.DeclineAsync(otherOwner, otherBakery, s.Request, "x", Ct));
        Assert.Equal(RespondRequestOutcome.RequestNotFound, await Workspace.DeclineAsync(s.Owner, s.Bakery, long.MaxValue, "x", Ct));
        Assert.Equal("pending", await SendStatusAsync(s));

        await database.AdminExecuteAsync(
            "UPDATE bakery_members SET status = 'active' WHERE bakery_id = @b AND user_id = @u", ("@b", s.Bakery), ("@u", staff));
        await Workspace.MarkViewedAsync(staff, s.Bakery, s.Request, Ct);
        Assert.Equal("viewed", await SendStatusAsync(s));
        Assert.Equal(RespondRequestOutcome.Saved, await Workspace.DeclineAsync(staff, s.Bakery, s.Request, "Kín lịch", Ct));
        await Workspace.MarkViewedAsync(staff, s.Bakery, s.Request, Ct);
        Assert.Equal("declined", await SendStatusAsync(s));
    }

    // ---------- Kết quả với từng tiệm, quá hạn ----------

    [MySqlFact]
    public async Task Bakeries_not_chosen_see_only_that_another_bakery_was_chosen_even_after_the_order_is_rejected()
    {
        var s = await SceneAsync();
        var (otherBakery, otherOwner) = await BakeryAsync();
        Assert.Equal(SendToBakeryOutcome.Sent, await Requests.SendToBakeryAsync(s.Request, s.Customer, otherBakery, Ct));
        Assert.Equal(BakeryRequestOutcomes.Open, await OutcomeAsync(s.Owner, s.Bakery, s.Request));

        var order = (await Orders.AcceptAsync(s.Customer, s.Request, await QuoteAsync(s), Contact, Ct)).OrderId!.Value;
        Assert.Equal(BakeryRequestOutcomes.OrderedHere, await OutcomeAsync(s.Owner, s.Bakery, s.Request));
        Assert.Equal(BakeryRequestOutcomes.ChoseOther, await OutcomeAsync(otherOwner, otherBakery, s.Request));

        Assert.Equal(OrderWriteOutcome.Saved, (await Orders.DecideAsync(s.Owner, s.Bakery, order, "reject", "Hết hàng", Ct)).Outcome);
        Assert.Equal(BakeryRequestOutcomes.ChoseOther, await OutcomeAsync(otherOwner, otherBakery, s.Request));
        var item = Assert.Single((await Workspace.ListInboxAsync(otherOwner, otherBakery, null, null, 1, 20, Ct))!.Items);
        Assert.Equal((BakeryRequestOutcomes.ChoseOther, "Nguyễn Khách"), (item.Outcome, item.CustomerName));
        Assert.Null((await Requests.FindForCustomerAsync(s.Request, s.Customer, Ct))!.CancelledAt);
    }

    [MySqlFact]
    public async Task Overdue_request_blocks_new_and_revised_quotes_but_not_withdraw_or_accepting_a_valid_quote()
    {
        var withdrawn = await SceneAsync();
        var withdrawnQuote = await QuoteAsync(withdrawn);
        await PickupPassedAsync(withdrawn.Request);
        Assert.Equal(QuoteWriteOutcome.RequestOverdue,
            (await Quotes.ReviseAsync(withdrawn.Owner, withdrawn.Bakery, withdrawn.Request, withdrawnQuote, QuoteContent(), Ct)).Outcome);
        Assert.Equal("submitted", await StatusAsync("quotes", withdrawnQuote));
        Assert.Equal(QuoteWriteOutcome.Saved,
            (await Quotes.WithdrawAsync(withdrawn.Owner, withdrawn.Bakery, withdrawn.Request, withdrawnQuote, "Đổi lịch", Ct)).Outcome);
        Assert.Equal(QuoteWriteOutcome.RequestOverdue,
            (await Quotes.CreateAsync(withdrawn.Owner, withdrawn.Bakery, withdrawn.Request, QuoteContent(), Ct)).Outcome);

        var accepted = await SceneAsync();
        var quote = await QuoteAsync(accepted);
        await PickupPassedAsync(accepted.Request);
        Assert.Equal(OrderWriteOutcome.Saved, (await Orders.AcceptAsync(accepted.Customer, accepted.Request, quote, Contact, Ct)).Outcome);
    }

    // ---------- Đồng thời ----------

    [MySqlFact]
    public async Task Concurrent_decline_and_create_quote_let_exactly_one_win()
    {
        for (var round = 0; round < 8; round++)
        {
            var s = await SceneAsync();
            var decline = Task.Run(() => Workspace.DeclineAsync(s.Owner, s.Bakery, s.Request, "Kín lịch", Ct));
            var create = Task.Run(() => Quotes.CreateAsync(s.Owner, s.Bakery, s.Request, QuoteContent(), Ct));
            await Task.WhenAll(decline, create);

            var quotes = await CountAsync("SELECT COUNT(*) FROM quotes WHERE design_request_id = @r", s.Request);
            if ((await decline) == RespondRequestOutcome.Saved)
            {
                Assert.Equal(QuoteWriteOutcome.RequestDeclined, (await create).Outcome);
                Assert.Equal(("declined", 0L), (await SendStatusAsync(s), quotes));
            }
            else
            {
                Assert.Equal((RespondRequestOutcome.QuoteMustBeWithdrawn, QuoteWriteOutcome.Saved), (await decline, (await create).Outcome));
                Assert.Equal(("quoted", 1L), (await SendStatusAsync(s), quotes));
            }
        }
    }

    [MySqlFact]
    public async Task Concurrent_cancel_and_accept_let_exactly_one_win()
    {
        for (var round = 0; round < 8; round++)
        {
            var s = await SceneAsync();
            var quote = await QuoteAsync(s);
            var cancel = Task.Run(() => Requests.CancelAsync(s.Request, s.Customer, null, Ct));
            var accept = Task.Run(() => Orders.AcceptAsync(s.Customer, s.Request, quote, Contact, Ct));
            await Task.WhenAll(cancel, accept);

            var cancelled = (await cancel) == CancelRequestOutcome.Cancelled;
            Assert.Equal(cancelled ? OrderWriteOutcome.RequestNotOpen : OrderWriteOutcome.Saved, (await accept).Outcome);
            Assert.Equal(cancelled ? 0 : 1, await CountAsync("SELECT COUNT(*) FROM orders WHERE design_request_id = @r", s.Request));
            Assert.Equal(cancelled ? "cancelled" : "ordered", await StatusAsync("design_requests", s.Request));
            Assert.Equal(cancelled ? "not_selected" : "accepted", await StatusAsync("quotes", quote));
            if (!cancelled) Assert.Equal(CancelRequestOutcome.RequestNotOpen, await cancel);
        }
    }

    [MySqlFact]
    public async Task Concurrent_viewed_never_overwrites_a_quote()
    {
        for (var round = 0; round < 8; round++)
        {
            var s = await SceneAsync();
            var create = Task.Run(() => Quotes.CreateAsync(s.Owner, s.Bakery, s.Request, QuoteContent(), Ct));
            await Task.WhenAll(create, Task.Run(() => Workspace.MarkViewedAsync(s.Owner, s.Bakery, s.Request, Ct)));

            Assert.Equal(QuoteWriteOutcome.Saved, (await create).Outcome);
            Assert.Equal("quoted", await SendStatusAsync(s));
        }
    }
}
