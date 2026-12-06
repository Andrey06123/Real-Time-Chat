using Microsoft.AspNetCore.SignalR;
using RealTimeChat.Api.Common;

namespace RealTimeChat.Api.Hubs;

/// <summary>Surfaces expected <see cref="AppException"/> messages to the caller as <see cref="HubException"/>.</summary>
public sealed class AppExceptionHubFilter : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(invocationContext);
        }
        catch (AppException ex)
        {
            throw new HubException(ex.Message, ex);
        }
    }
}
