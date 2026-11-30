using Grpc.Core;

namespace Owosd.Security;

public static class CallerExtensions
{
    /// <summary>
    /// The app making this call, as checked by the PermissionInterceptor.
    /// Services use this to know who is calling (Settings needs the app id in M3).
    /// </summary>
    public static LaunchGrant GetCaller(this ServerCallContext context) =>
        context.UserState.TryGetValue(PermissionInterceptor.GrantKey, out var value)
        && value is LaunchGrant grant
            ? grant
            : throw new InvalidOperationException(
                "No caller on this call. Is the PermissionInterceptor registered?");
}