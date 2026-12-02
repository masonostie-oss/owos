using Grpc.Core;
using Owos.Api;
using Owos.Api.V1;
using Owosd.Security;
using Owosd.Storage;
using Status = Grpc.Core.Status;

namespace Owosd.Services;

/// <summary>
/// The Settings service: Get, Set and Watch.
/// The permission a call needs depends on the key: system keys (owos.*) need
/// settings.read or settings.write, and an app's own keys need none. A method
/// attribute can't see the key, so every call is [AnyApp] and the key check is done here.
/// </summary>
public sealed class SettingsService(SettingsHub hub, ILogger<SettingsService> logger)
    : Settings.SettingsBase
{
    [AnyApp]
    public override Task<Setting> Get(GetSettingRequest request, ServerCallContext context)
    {
        var caller = context.GetCaller();
        var address = ResolveKey(request.Key, caller);

        if (address.IsSystem)
        {
            Require(caller, OwosPermissions.SettingsRead, request.Key);
        }

        var value = hub.Get(address);
        return Task.FromResult(new Setting { Key = request.Key, Value = value });
    }

    [AnyApp]
    public override Task<Setting> Set(SetSettingRequest request, ServerCallContext context)
    {
        var caller = context.GetCaller();
        var address = ResolveKey(request.Key, caller);

        if (address.IsSystem)
        {
            Require(caller, OwosPermissions.SettingsWrite, request.Key);
        }

        // value left out = clear. value sent but empty = a mistake, so say so.
        if (request.Value is { KindCase: SettingValue.KindOneofCase.None })
        {
            throw InvalidArgument("The value has no type set. Leave value out to clear the key.");
        }

        try
        {
            var stored = hub.Set(address, request.Value);

            // Keys only. Values stay out of the log.
            logger.LogInformation("{AppId} {Action} {Key}",
                caller.AppId, request.Value is null ? "cleared" : "set", address.FullKey);

            return Task.FromResult(new Setting { Key = request.Key, Value = stored });
        }
        catch (SettingTypeMismatchException ex)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message));
        }
    }

    [AnyApp]
    public override async Task Watch(
        WatchSettingsRequest request,
        IServerStreamWriter<Setting> responseStream,
        ServerCallContext context)
    {
        var caller = context.GetCaller();

        if (!SettingKeys.IsValidPrefix(request.Prefix))
        {
            throw InvalidArgument(
                "Not a valid prefix. Use \"\" for your own keys, \"owos.\" for system keys, or a key with or without a trailing dot.");
        }

        var (owner, namePrefix) = SettingKeys.ResolvePrefix(request.Prefix, caller.AppId);

        if (owner == SettingAddress.SystemOwner)
        {
            Require(caller, OwosPermissions.SettingsRead, request.Prefix);
        }

        var cancel = context.CancellationToken;
        using var watch = hub.Watch(owner, namePrefix, request.IncludeCurrent);

        try
        {
            foreach (var setting in watch.Current)
            {
                await responseStream.WriteAsync(setting);
            }

            // Runs until the app closes the stream or owosd stops.
            await foreach (var change in watch.Changes.ReadAllAsync(cancel))
            {
                await responseStream.WriteAsync(change);
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // The app went away. A normal end, nothing to report.
        }
        catch (Exception ex) when (ex is SettingsWatchOverflowException
                                   || ex.InnerException is SettingsWatchOverflowException)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted,
                "This watch fell too far behind and was ended. Watch again with include_current set to catch up."));
        }
    }

    private static SettingAddress ResolveKey(string key, LaunchGrant caller)
    {
        if (!SettingKeys.IsValidKey(key))
        {
            throw InvalidArgument(
                $"Not a valid key. Use lowercase letters, digits, _ and -, in parts split by dots, at most {SettingKeys.MaxLength} characters.");
        }

        return SettingKeys.Resolve(key, caller.AppId);
    }

    private void Require(LaunchGrant caller, string permission, string key)
    {
        if (caller.Permissions.Contains(permission))
        {
            return;
        }

        logger.LogWarning("Refused {Key} for {AppId}: missing {Permission}.", key, caller.AppId, permission);
        throw new RpcException(new Status(StatusCode.PermissionDenied,
            $"{caller.AppId} does not have the {permission} permission, which system (owos.*) keys need."));
    }

    private static RpcException InvalidArgument(string message) =>
        new(new Status(StatusCode.InvalidArgument, message));
}