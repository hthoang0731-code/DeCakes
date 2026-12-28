using System.Text.Json;
using DeCakes.Application.Orders;
using DeCakes.Application.Quotes;
using DeCakes.Infrastructure.Tests.MySql;

/// <summary>
/// Đóng vai chủ tiệm trong môi trường disposable: nhận lệnh qua file trong thư mục của lượt chạy, không mở cổng hay endpoint nào.
/// Báo giá và quyết định đơn đi qua IQuoteService/IOrderService thật (validator, store, procedure); không INSERT/UPDATE quotes hoặc orders.
/// Actor chỉ tồn tại trong database tạm và không có mật khẩu nên không đăng nhập được.
/// </summary>
sealed class BakeryHarness(string directory, IServiceProvider services, MySqlTestDatabase fixture, IReadOnlyDictionary<long, (string Name, long OwnerId)> bakeries)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task ProcessPendingAsync()
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.request.json"))
        {
            var id = Path.GetFileName(file)[..^".request.json".Length];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            object response;
            try
            {
                var command = JsonSerializer.Deserialize<HarnessCommand>(await File.ReadAllTextAsync(file), Json)
                    ?? throw new InvalidOperationException("Lệnh rỗng.");
                response = await ExecuteAsync(command);
            }
            catch (Exception exception)
            {
                response = new { ok = false, outcome = "HARNESS_ERROR", detail = exception.GetType().Name };
            }
            File.Delete(file);
            var temporary = Path.Combine(directory, id + ".response.tmp");
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(response, Json));
            File.Move(temporary, Path.Combine(directory, id + ".response.json"));
        }
    }

    private async Task<object> ExecuteAsync(HarnessCommand command)
    {
        if (command.Command == "bakeries")
            return new { ok = true, bakeries = bakeries.Select(entry => new { bakeryId = entry.Key, name = entry.Value.Name }) };
        if (command.Command == "request-metadata") return await RequestMetadataAsync(command.RequestId);
        if (command.Command == "inbox-metadata") return await InboxMetadataAsync(command.BakeryId, command.RequestId);
        if (command.Command == "onboarding-metadata") return await OnboardingMetadataAsync(command.BakeryId);
        if (command.Command is "seed-plan" or "set-plan-status" or "create-admin" or "attach-staff") return await OnboardingFixtureAsync(command);
        if (command.Command is "attach-member" or "remove-member" or "verify-customer-email" or "set-bakery-status" or "set-subscription" or "set-order-pickup")
            return await FixtureSetupAsync(command);
        var actor = bakeries.TryGetValue(command.BakeryId, out var bakery) ? bakery.OwnerId : throw new InvalidOperationException("Tiệm không thuộc fixture.");
        await using var scope = services.CreateAsyncScope();
        var quotes = scope.ServiceProvider.GetRequiredService<IQuoteService>();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        return command.Command switch
        {
            "create-quote" => Quote(await quotes.CreateAsync(actor, command.BakeryId, command.RequestId, command.ToInput(), CancellationToken.None)),
            "revise-quote" => Quote(await quotes.ReviseAsync(actor, command.BakeryId, command.RequestId, command.QuoteId!.Value, command.ToInput(), CancellationToken.None)),
            "withdraw-quote" => Quote(await quotes.WithdrawAsync(actor, command.BakeryId, command.RequestId, command.QuoteId!.Value, new WithdrawQuoteInput(command.Reason), CancellationToken.None)),
            "decide-order" => Order(await orders.DecideAsync(actor, command.BakeryId, command.OrderId!.Value, new OrderDecisionInput(command.Decision, command.Reason), CancellationToken.None)),
            _ => throw new InvalidOperationException("Lệnh không được hỗ trợ."),
        };
    }

    private async Task<object> RequestMetadataAsync(long requestId)
    {
        async Task<long> Count(string sql) => Convert.ToInt64(await fixture.AdminScalarAsync(sql, ("@r", requestId)));
        return new
        {
            ok = true,
            requestStatus = await fixture.AdminScalarAsync("SELECT status FROM design_requests WHERE id=@r", ("@r", requestId)),
            orders = await Count("SELECT COUNT(*) FROM orders WHERE design_request_id=@r"),
            quotes = await Count("SELECT COUNT(*) FROM quotes WHERE design_request_id=@r"),
            superseded = await Count("SELECT COUNT(*) FROM quotes WHERE design_request_id=@r AND status='superseded'"),
            accepted = await Count("SELECT COUNT(*) FROM quotes WHERE design_request_id=@r AND status='accepted'"),
            notSelected = await Count("SELECT COUNT(*) FROM quotes WHERE design_request_id=@r AND status='not_selected'"),
        };
    }

    private async Task<object> InboxMetadataAsync(long bakeryId, long requestId)
    {
        var parameters = new (string, object?)[] { ("@b", bakeryId), ("@r", requestId) };
        return new
        {
            ok = true,
            status = await fixture.AdminScalarAsync("SELECT status FROM request_bakeries WHERE design_request_id=@r AND bakery_id=@b", parameters),
            responded = Convert.ToInt64(await fixture.AdminScalarAsync("SELECT COUNT(*) FROM request_bakeries WHERE design_request_id=@r AND bakery_id=@b AND responded_at IS NOT NULL", parameters)),
        };
    }

    // Chỉ SELECT: đối chiếu kết quả của luồng onboarding chạy qua giao diện.
    private async Task<object> OnboardingMetadataAsync(long bakeryId)
    {
        var parameters = new (string, object?)[] { ("@b", bakeryId) };
        const string Trial = "FROM bakery_subscription_periods WHERE bakery_id=@b AND period_kind='trial'";
        async Task<long> Count(string sql) => Convert.ToInt64(await fixture.AdminScalarAsync(sql, parameters));
        return new
        {
            ok = true,
            profileStatus = await fixture.AdminScalarAsync("SELECT profile_status FROM bakeries WHERE id=@b", parameters),
            selectedPlan = await fixture.AdminScalarAsync("SELECT sp.code FROM bakery_subscriptions bs JOIN subscription_plans sp ON sp.id=bs.plan_id WHERE bs.bakery_id=@b", parameters),
            trialPeriods = await Count($"SELECT COUNT(*) {Trial}"),
            paidPeriods = await Count("SELECT COUNT(*) FROM bakery_subscription_periods WHERE bakery_id=@b AND period_kind<>'trial'"),
            trialStartsAt = await fixture.AdminScalarAsync($"SELECT DATE_FORMAT(starts_at,'%Y-%m-%dT%H:%i:%s.%fZ') {Trial}", parameters),
            trialEndsAt = await fixture.AdminScalarAsync($"SELECT DATE_FORMAT(ends_at,'%Y-%m-%dT%H:%i:%s.%fZ') {Trial}", parameters),
            trialMicroseconds = await fixture.AdminScalarAsync($"SELECT TIMESTAMPDIFF(MICROSECOND,starts_at,ends_at) {Trial}", parameters),
            reviewEvents = await Count("SELECT COUNT(*) FROM bakery_review_events WHERE bakery_id=@b"),
            approvals = await Count("SELECT COUNT(*) FROM bakery_review_events WHERE bakery_id=@b AND event_type='approved'"),
        };
    }

    // Setup cho nghiệm thu onboarding trên database disposable: danh mục gói, admin, staff. Không nhận mật khẩu và không ghi
    // email_verified_at, profile_status, gói đã chọn hoặc kỳ sử dụng. Admin không có mật khẩu: tự đặt qua quên mật khẩu và hộp thư local.
    private async Task<object> OnboardingFixtureAsync(HarnessCommand command)
    {
        switch (command.Command)
        {
            case "seed-plan":
                return new
                {
                    ok = true,
                    planId = await fixture.AdminExecuteAsync(
                        "INSERT INTO subscription_plans (code, name, status, monthly_price, yearly_price) VALUES (@c, @n, 'active', @m, @y)",
                        ("@c", command.PlanCode), ("@n", command.PlanName), ("@m", command.MonthlyPrice), ("@y", command.YearlyPrice)),
                };
            case "set-plan-status":
                if (command.PlanStatus is not ("active" or "retired")) throw new InvalidOperationException("Trạng thái gói không hợp lệ.");
                await RequireOneAsync("UPDATE subscription_plans SET status=@s WHERE code=@c", ("@s", command.PlanStatus), ("@c", command.PlanCode));
                break;
            case "create-admin":
                await RequireOneAsync("INSERT INTO users (email, full_name, system_role, status) VALUES (@e, 'Quản trị viên local', 'admin', 'active')", ("@e", command.Email));
                break;
            case "attach-staff":
                await RequireOneAsync(
                    "INSERT INTO bakery_members (bakery_id, user_id, member_role) SELECT @b, id, 'staff' FROM users WHERE email=@e AND system_role='bakery'",
                    ("@b", command.BakeryId), ("@e", command.Email));
                break;
        }
        return new { ok = true };
    }

    // Chỉ setup dữ liệu nghiệm thu trên database disposable, không phải luồng onboarding production. Không nhận hoặc ghi mật khẩu:
    // tài khoản tiệm tự đăng ký qua Accounts thật, fixture chỉ gắn membership vào tiệm mẫu của lượt chạy.
    private async Task<object> FixtureSetupAsync(HarnessCommand command)
    {
        var email = command.Email;
        if (command.Command == "verify-customer-email")
        {
            await RequireOneAsync("UPDATE users SET email_verified_at=UTC_TIMESTAMP(3) WHERE email=@e AND system_role='customer'", ("@e", email));
            return new { ok = true };
        }
        if (!bakeries.ContainsKey(command.BakeryId)) throw new InvalidOperationException("Tiệm không thuộc fixture.");
        switch (command.Command)
        {
            case "attach-member":
                if (command.MemberRole is not ("owner" or "staff")) throw new InvalidOperationException("Vai trò không hợp lệ.");
                await RequireOneAsync(
                    "INSERT INTO bakery_members (bakery_id, user_id, member_role) SELECT @b, id, @m FROM users WHERE email=@e AND system_role='bakery'",
                    ("@b", command.BakeryId), ("@m", command.MemberRole), ("@e", email));
                break;
            case "remove-member":
                await RequireOneAsync(
                    "UPDATE bakery_members m JOIN users u ON u.id=m.user_id SET m.status='removed' WHERE m.bakery_id=@b AND u.email=@e",
                    ("@b", command.BakeryId), ("@e", email));
                break;
            case "set-bakery-status":
                if (command.ProfileStatus is not ("active" or "suspended")) throw new InvalidOperationException("Trạng thái không hợp lệ.");
                await RequireOneAsync("UPDATE bakeries SET profile_status=@s WHERE id=@b", ("@s", command.ProfileStatus), ("@b", command.BakeryId));
                break;
            case "set-order-pickup":
                await RequireOneAsync("UPDATE orders SET agreed_pickup_at=@p WHERE id=@o AND bakery_id=@b",
                    ("@p", DateTime.UtcNow.AddHours(-command.PickupHoursAgo!.Value)), ("@o", command.OrderId), ("@b", command.BakeryId));
                break;
            case "set-subscription":
                var now = DateTime.UtcNow;
                await RequireOneAsync("UPDATE bakery_subscription_periods SET starts_at=@s, ends_at=@e WHERE bakery_id=@b",
                    ("@s", now.AddDays(-30)), ("@e", command.SubscriptionActive == true ? now.AddDays(30) : now.AddDays(-1)), ("@b", command.BakeryId));
                break;
        }
        return new { ok = true };
    }

    private async Task RequireOneAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await fixture.AdminFactory.OpenConnectionAsync();
        await using var command = MySqlTestDatabase.Command(connection, sql, parameters);
        if (await command.ExecuteNonQueryAsync() == 0) throw new InvalidOperationException("Không có dòng nào khớp.");
    }

    private static object Quote(SaveQuoteResult result) => result switch
    {
        SaveQuoteResult.Saved saved => new { ok = true, quote = saved.Quote },
        SaveQuoteResult.ValidationFailed failed => new { ok = false, outcome = "VALIDATION", errors = failed.Errors },
        SaveQuoteResult.Rejected rejected => new { ok = false, outcome = rejected.Reason.ToString() },
        _ => throw new InvalidOperationException("Kết quả không mong đợi."),
    };

    private static object Order(SaveOrderResult result) => result switch
    {
        SaveOrderResult.Saved saved => new { ok = true, order = saved.Order },
        SaveOrderResult.ValidationFailed failed => new { ok = false, outcome = "VALIDATION", errors = failed.Errors },
        SaveOrderResult.Rejected rejected => new { ok = false, outcome = rejected.Reason.ToString() },
        _ => throw new InvalidOperationException("Kết quả không mong đợi."),
    };

    private sealed record HarnessCommand(
        string Command, long BakeryId, long RequestId, long? QuoteId, long? OrderId, decimal? Price, string? SizeDescription, int? Servings,
        string? Flavor, string? DecorationDescription, string? InscriptionText, string? Note, string? EstimatedPickupAt, string? ValidUntil,
        string? Decision, string? Reason, string? Email, string? MemberRole, string? ProfileStatus, bool? SubscriptionActive,
        string? PlanCode, string? PlanName, decimal? MonthlyPrice, decimal? YearlyPrice, string? PlanStatus, int? PickupHoursAgo)
    {
        public QuoteInput ToInput() => new(Price, SizeDescription, Servings, Flavor, DecorationDescription, InscriptionText, Note, EstimatedPickupAt, ValidUntil, null);
    }
}
