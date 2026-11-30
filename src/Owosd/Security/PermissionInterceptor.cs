using Grpc.Core;
using Grpc.Core.Interceptors;
using Owos.Api;

namespace Owosd.Security;

/// <summary>
/// Runs before every owosd call. Checks the launch token, then checks the
/// call's permission against the app's grant. Gen 1 enforces permissions here,
/// at the API. The real sandbox arrives with the gen 2 installer.
/// </summary>
public sealed class PermissionInterceptor(
    TokenRegistry tokens,
    ILogger<PermissionInterceptor> logger) : Interceptor
{
    /// <summary>Where the caller's grant is kept for the service to read.</summary>
    internal const string GrantKey = "owos.grant";

    // One override per gRPC call shape. All four do the same check first.

    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        Authorize(context);
        return continuation(request, context);
    }

    public override Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        ServerCallContext context,
        ClientStreamingServerMethod<TRequest, TResponse> continuation)
    {
        Authorize(context);
        return continuation(requestStream, context);
    }

    public override Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        Authorize(context);
        return continuation(request, responseStream, context);
    }

    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        DuplexStreamingServerMethod<TRequest, TResponse> continuation)
    {
        Authorize(context);
        return continuation(requestStream, responseStream, context);
    }

    private void Authorize(ServerCallContext context)
    {
        // 1. Find the rule on the service method: [RequiresPermission] or [AnyApp].
        var metadata = context.GetHttpContext().GetEndpoint()?.Metadata;
        var required = metadata?.GetMetadata<RequiresPermissionAttribute>();
        var anyApp = metadata?.GetMetadata<AnyAppAttribute>();

        if (required is null && anyApp is null)
        {
            logger.LogError("{Method} has no permission rule. Add [RequiresPermission] or [AnyApp].", context.Method);
            throw new RpcException(new Status(StatusCode.Internal,
                $"{context.Method} has no permission rule."));
        }

        // 2. The caller must send a live launch token.
        var token = context.RequestHeaders.GetValue(OwosApi.TokenHeader);
        if (string.IsNullOrEmpty(token) || !tokens.TryGet(token, out var grant))
        {
            logger.LogWarning("Refused {Method}: no valid launch token.", context.Method);
            throw new RpcException(new Status(StatusCode.Unauthenticated,
                "No valid launch token. Apps get one from owosd when they are launched."));
        }

        // 3. If the call needs a permission, the app's grant must include it.
        if (required is not null && !grant.Permissions.Contains(required.Permission))
        {
            logger.LogWarning("Refused {Method} for {AppId}: missing {Permission}.",
                context.Method, grant.AppId, required.Permission);
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                $"{grant.AppId} does not have the {required.Permission} permission."));
        }

        // 4. Allowed. Leave the grant where the service can read it (context.GetCaller()).
        context.UserState[GrantKey] = grant;
    }
}