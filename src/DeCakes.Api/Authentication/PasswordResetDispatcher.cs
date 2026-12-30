using System.Threading.Channels;
using DeCakes.Application.Accounts;

namespace DeCakes.Api.Authentication;

/// <summary>
/// Xử lý yêu cầu quên mật khẩu ở nền: tra tài khoản, cấp token và gửi email chạy sau khi client đã nhận 202, nên thời gian
/// phản hồi không cho biết email có tài khoản hay không. Hàng đợi chỉ nằm trong bộ nhớ: khi dừng ứng dụng bình thường thì
/// làm nốt trong thời gian chờ tắt của host; tiến trình chết đột ngột thì mất và người dùng gửi lại yêu cầu.
/// </summary>
public sealed class PasswordResetDispatcher(
    IServiceScopeFactory scopes, ILogger<PasswordResetDispatcher> logger) : BackgroundService
{
    private const int Capacity = 500;
    private const int MaxConcurrency = 4;

    private readonly Channel<ForgotPasswordRequest> _queue = Channel.CreateBounded<ForgotPasswordRequest>(Capacity);

    /// <summary>False khi hàng đợi đầy hoặc ứng dụng đang dừng; không phụ thuộc email được gửi lên.</summary>
    public bool TryEnqueue(ForgotPasswordRequest request) => _queue.Writer.TryWrite(request);

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        if (ExecuteTask is { } running)
        {
            await running.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await base.StopAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Parallel.ForEachAsync(
            _queue.Reader.ReadAllAsync(stoppingToken),
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = stoppingToken },
            async (request, cancellationToken) => await ProcessAsync(request, cancellationToken));

    // Lỗi của một yêu cầu không được làm dừng hàng đợi. Không ghi email hay token.
    private async Task ProcessAsync(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var security = scope.ServiceProvider.GetRequiredService<IAccountSecurityService>();
            if (await security.ForgotPasswordAsync(request, cancellationToken)
                is ForgotPasswordResult.Accepted { Outcome: EmailDispatchOutcome.DeliveryFailed })
            {
                logger.LogWarning("Không gửi được email đặt lại mật khẩu.");
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Lỗi khi xử lý yêu cầu quên mật khẩu.");
        }
    }
}
