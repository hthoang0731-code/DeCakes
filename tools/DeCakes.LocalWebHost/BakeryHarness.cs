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
        var actor = bakeries.TryGetValue(command.BakeryId, out var bakery) ? bakery.OwnerId : throw new InvalidOperationException("Tiệm không thuộc fixture.");
        await using var scope = services.CreateAsyncScope();
        var quotes = scope.ServiceProvider.GetRequiredService<IQuoteService>();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        return command.Command switch
        {
            "create-quote" => Quote(await quotes.CreateAsync(actor, command.BakeryId, command.RequestId, command.ToInput(), CancellationToken.None)),
            "revise-quote" => Quote(await quotes.ReviseAsync(actor, command.BakeryId, command.RequestId, command.QuoteId!.Value, command.ToInput(), CancellationToken.None)),
            "withdraw-quote" => Quote(await quotes.WithdrawAsync(actor, command.BakeryId, command.RequestId, command.QuoteId!.Value, CancellationToken.None)),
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
        string? Decision, string? Reason)
    {
        public QuoteInput ToInput() => new(Price, SizeDescription, Servings, Flavor, DecorationDescription, InscriptionText, Note, EstimatedPickupAt, ValidUntil, null);
    }
}
