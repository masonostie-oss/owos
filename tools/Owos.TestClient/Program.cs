using Grpc.Core;
using Owos.Api.Dev;
using Owos.Api.V1;
using Owos.Sdk;

// M2 + M3 check. Start owosd in Development mode first:
//   dotnet run --project src/Owosd -- --environment Development
// Then run this. Every line should say PASS.
// Then restart owosd and run it again with "restart" to check that settings were saved:
//   dotnet run --project tools/Owos.TestClient -- restart

var failures = 0;
var restartFile = Path.Combine(Path.GetTempPath(), "owos-m3-restart-check.txt");

// ----- Second run, after owosd was restarted -----

if (args.Length > 0 && args[0] == "restart")
{
    await Check("The saved value survived the owosd restart", async () =>
    {
        if (!File.Exists(restartFile))
        {
            throw new Exception("Run the test client once without \"restart\" first.");
        }

        var expected = long.Parse(File.ReadAllText(restartFile));
        using var owos = OwosClient.Connect(token: "dev-full");
        var value = await owos.GetSettingAsync("owos.test.restart");

        if (value is not { KindCase: SettingValue.KindOneofCase.IntValue } || value.IntValue != expected)
        {
            throw new Exception($"expected {expected}, got {value?.ToString() ?? "no value"}");
        }

        return $"owos.test.restart is still {expected}";
    });

    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "M3 restart check: PASS" : "M3 restart check: FAILED");
    return failures == 0 ? 0 : 1;
}

// ----- M2: tokens and permissions -----

// 1. A valid token can call an [AnyApp] method.
await Check("GetSystemInfo with a valid token works", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-full");
    var info = await owos.GetSystemInfoAsync();
    return $"{info.OsName} {info.OsVersion}, API level {info.ApiLevel}, owosd {info.DaemonVersion}";
});

// 2. An app that has dev.ping can call Ping.
await Check("Ping with the permission works", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-full");
    var reply = await new DevCheck.DevCheckClient(owos.CallInvoker).PingAsync(new PingRequest());
    return reply.Message;
});

// 3. An app without dev.ping is refused with PermissionDenied.
await ExpectRefused("Ping without the permission is refused", "dev-none", StatusCode.PermissionDenied,
    owos => new DevCheck.DevCheckClient(owos.CallInvoker).PingAsync(new PingRequest()).ResponseAsync);

// 4. A made-up token is refused with Unauthenticated.
await ExpectRefused("Ping with a fake token is refused", "not-a-real-token", StatusCode.Unauthenticated,
    owos => new DevCheck.DevCheckClient(owos.CallInvoker).PingAsync(new PingRequest()).ResponseAsync);

// ----- M3: Settings -----

// 5. Set a system key and read it back.
await Check("Set and Get a system setting", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-full");
    await owos.ClearSettingAsync("owos.test.color");
    await owos.SetSettingAsync("owos.test.color", "teal");
    var value = await owos.GetSettingAsync("owos.test.color");

    if (value?.StringValue != "teal")
    {
        throw new Exception($"expected teal, got {value?.ToString() ?? "no value"}");
    }

    return "owos.test.color = teal";
});

// 6. The main M3 test: one client changes a setting, a second client's Watch sees it.
await Check("A change reaches a second client's Watch, in order", async () =>
{
    using var writer = OwosClient.Connect(token: "dev-full");
    using var watcher = OwosClient.Connect(token: "dev-full");
    const string key = "owos.test.watch.color";

    await writer.ClearSettingAsync(key);
    await writer.SetSettingAsync(key, "start");

    // Give up after 5 seconds rather than hang if an event never comes.
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var changes = watcher
        .WatchSettingsAsync("owos.test.watch.", includeCurrent: true, timeout.Token)
        .GetAsyncEnumerator();

    // The current value comes first. Getting it proves the watch is live.
    ExpectText(await NextAsync(changes), key, "start");

    await writer.SetSettingAsync(key, "red");
    await writer.SetSettingAsync(key, "blue");
    await writer.ClearSettingAsync(key);

    ExpectText(await NextAsync(changes), key, "red");
    ExpectText(await NextAsync(changes), key, "blue");

    var cleared = await NextAsync(changes);
    if (cleared.Key != key || cleared.Value is not null)
    {
        throw new Exception($"expected {key} cleared, got {cleared}");
    }

    return "start, red, blue, cleared";
});

// 7. An app's own keys need no permission, and other apps can't see them.
await Check("An app's own keys need no permission and stay private", async () =>
{
    using var none = OwosClient.Connect(token: "dev-none");
    using var full = OwosClient.Connect(token: "dev-full");

    await none.SetSettingAsync("test.note", "from none");
    await full.ClearSettingAsync("test.note");

    var mine = await none.GetSettingAsync("test.note");
    var theirs = await full.GetSettingAsync("test.note");

    if (mine?.StringValue != "from none")
    {
        throw new Exception($"dev.test.none got {mine?.ToString() ?? "no value"} for its own note");
    }

    if (theirs is not null)
    {
        throw new Exception($"dev.test.full could see {theirs}");
    }

    return "dev.test.none sees its note, dev.test.full doesn't";
});

// 8. Reading a system key without settings.read is refused.
await ExpectRefused("Get of a system key without settings.read is refused", "dev-none",
    StatusCode.PermissionDenied, owos => owos.GetSettingAsync("owos.test.color"));

// 9. Writing a system key without settings.write is refused.
await ExpectRefused("Set of a system key without settings.write is refused", "dev-none",
    StatusCode.PermissionDenied, owos => owos.SetSettingAsync("owos.test.color", "red"));

// 10. A key keeps its type until it is cleared.
await ExpectRefused("Changing a key's type is refused", "dev-full", StatusCode.FailedPrecondition,
    async owos =>
    {
        await owos.ClearSettingAsync("owos.test.type");
        await owos.SetSettingAsync("owos.test.type", "text");
        await owos.SetSettingAsync("owos.test.type", 5); // this one should be refused
    });

// 11. A badly formed key is refused.
await ExpectRefused("A badly formed key is refused", "dev-full", StatusCode.InvalidArgument,
    owos => owos.GetSettingAsync("Bad Key!"));

// 12. Save a value for the restart check.
await Check("A value is saved for the restart check", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-full");
    var number = Random.Shared.NextInt64(1, 1_000_000_000);

    await owos.ClearSettingAsync("owos.test.restart");
    await owos.SetSettingAsync("owos.test.restart", number);
    await File.WriteAllTextAsync(restartFile, number.ToString());

    return $"owos.test.restart = {number}";
});

Console.WriteLine();
Console.WriteLine(failures == 0 ? "M2 + M3 check: all PASS" : $"M2 + M3 check: {failures} FAILED");

if (failures == 0)
{
    Console.WriteLine("Last part: stop owosd (Ctrl+C), start it again, then run:");
    Console.WriteLine("  dotnet run --project tools/Owos.TestClient -- restart");
}

return failures == 0 ? 0 : 1;

// ----- Helpers -----

async Task Check(string name, Func<Task<string>> test)
{
    try
    {
        var result = await test();
        Console.WriteLine($"PASS  {name}  ({result})");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}  ({ex.Message})");
    }
}

async Task ExpectRefused(string name, string token, StatusCode expected, Func<OwosClient, Task> call)
{
    try
    {
        using var owos = OwosClient.Connect(token: token);
        await call(owos);
        failures++;
        Console.WriteLine($"FAIL  {name}  (the call was allowed)");
    }
    catch (RpcException ex) when (ex.StatusCode == expected)
    {
        Console.WriteLine($"PASS  {name}  ({ex.StatusCode}: {ex.Status.Detail})");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}  ({ex.Message})");
    }
}

static async Task<Setting> NextAsync(IAsyncEnumerator<Setting> changes)
{
    if (!await changes.MoveNextAsync())
    {
        throw new Exception("the watch ended early");
    }

    return changes.Current;
}

static void ExpectText(Setting setting, string key, string text)
{
    if (setting.Key != key || setting.Value?.StringValue != text)
    {
        throw new Exception($"expected {key} = {text}, got {setting}");
    }
}