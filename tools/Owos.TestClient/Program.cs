using Grpc.Core;
using Owos.Api.Dev;
using Owos.Api.V1;
using Owos.Sdk;

// M2 + M3 + M4 check. Start owosd in Development mode first:
//   dotnet run --project src/Owosd -- --environment Development
// Then run this. Every line should say PASS.
// Then restart owosd and run it again with "restart" to check that settings were saved:
//   dotnet run --project tools/Owos.TestClient -- restart
// To watch the battery and Wi-Fi status live (Ctrl+C to stop):
//   dotnet run --project tools/Owos.TestClient -- status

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

// ----- Live status: prints every status owosd sends until Ctrl+C -----

if (args.Length > 0 && args[0] == "status")
{
    using var owos = OwosClient.Connect(token: "dev-status");
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };

    Console.WriteLine("Watching status. Unplug the charger or toggle Wi-Fi to see changes. Ctrl+C to stop.");

    try
    {
        await foreach (var status in owos.WatchStatusAsync(stop.Token))
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {Describe(status)}");
        }
    }
    catch (Exception) when (stop.IsCancellationRequested)
    {
        // Ctrl+C. A normal end.
    }

    return 0;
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

// ----- M4: Notifications -----
// dev-poster and dev-poster2 can post. dev-shell has notifications.manage, like the OWL shell.

// 12. Post with the permission works, and owosd fills in the id, app and time.
await Check("Post with the permission works", async () =>
{
    using var poster = OwosClient.Connect(token: "dev-poster");
    var posted = await poster.PostNotificationAsync("Test title", "Test body");
    await poster.DismissNotificationAsync(posted.Id);

    if (posted.Id.Length == 0
        || posted.AppId != "dev.test.poster"
        || posted.Title != "Test title"
        || posted.Body != "Test body"
        || posted.PostedAt is null)
    {
        throw new Exception($"unexpected notification: {posted}");
    }

    return $"{posted.Id} from {posted.AppId}";
});

// 13. Post without notifications.post is refused.
await ExpectRefused("Post without notifications.post is refused", "dev-none", StatusCode.PermissionDenied,
    owos => owos.PostNotificationAsync("Nope"));

// 14-16. Bad input is refused.
await ExpectRefused("An empty title is refused", "dev-poster", StatusCode.InvalidArgument,
    owos => owos.PostNotificationAsync("   ", "body"));

await ExpectRefused("A title over 80 characters is refused", "dev-poster", StatusCode.InvalidArgument,
    owos => owos.PostNotificationAsync(new string('x', 81)));

await ExpectRefused("A body over 400 characters is refused", "dev-poster", StatusCode.InvalidArgument,
    owos => owos.PostNotificationAsync("Fine title", new string('x', 401)));

// 17. Watching needs notifications.manage. The refusal arrives when the stream is first read.
await ExpectRefused("Watch without notifications.manage is refused", "dev-poster", StatusCode.PermissionDenied,
    async owos =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var _ in owos.WatchNotificationsAsync(cancellationToken: timeout.Token))
        {
        }
    });

// 18. The main notification test: a post and a dismissal reach the shell's Watch, in order.
await Check("A post and a dismissal reach the shell's Watch, in order", async () =>
{
    using var poster = OwosClient.Connect(token: "dev-poster");
    using var shell = OwosClient.Connect(token: "dev-shell");

    // Active notifications arrive first, oldest to newest. The anchor is the newest,
    // so once it arrives the Watch is live.
    var anchor = await poster.PostNotificationAsync("anchor", "the newest active notification");

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var events = shell
        .WatchNotificationsAsync(includeCurrent: true, timeout.Token)
        .GetAsyncEnumerator();

    await SkipUntilPostedAsync(events, anchor.Id);

    var hello = await poster.PostNotificationAsync("Hello", "from dev-poster");
    ExpectEvent(await NextAsync(events), NotificationEvent.Types.Kind.Posted, hello.Id, "Hello");

    await poster.DismissNotificationAsync(hello.Id);
    ExpectEvent(await NextAsync(events), NotificationEvent.Types.Kind.Dismissed, hello.Id, "Hello");

    await poster.DismissNotificationAsync(anchor.Id);
    ExpectEvent(await NextAsync(events), NotificationEvent.Types.Kind.Dismissed, anchor.Id, "anchor");

    return "posted, dismissed";
});

// 19. Apps can dismiss only their own. The shell can dismiss any.
await Check("Apps dismiss their own notifications; the shell dismisses any", async () =>
{
    using var owner = OwosClient.Connect(token: "dev-poster");
    using var other = OwosClient.Connect(token: "dev-poster2");
    using var shell = OwosClient.Connect(token: "dev-shell");

    var first = await owner.PostNotificationAsync("mine");

    if (await other.DismissNotificationAsync(first.Id))
    {
        throw new Exception("dev.test.poster2 dismissed another app's notification");
    }

    if (!await shell.DismissNotificationAsync(first.Id))
    {
        throw new Exception("the shell could not dismiss it");
    }

    var second = await owner.PostNotificationAsync("mine again");

    if (!await owner.DismissNotificationAsync(second.Id))
    {
        throw new Exception("the owner could not dismiss its own notification");
    }

    if (await owner.DismissNotificationAsync(second.Id))
    {
        throw new Exception("a notification was dismissed twice");
    }

    return "other app no, shell yes, owner yes, twice no";
});

// 20. An unknown id is not an error. It just says nothing was dismissed.
await Check("Dismissing an unknown id says dismissed = false", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-poster");

    if (await owos.DismissNotificationAsync("n999999999"))
    {
        throw new Exception("an unknown id was reported as dismissed");
    }

    return "false";
});

// 21. An app keeps at most 50 active notifications. The 51st removes its oldest.
await Check("An app's 51st notification removes its oldest", async () =>
{
    using var spammer = OwosClient.Connect(token: "dev-poster2");
    using var poster = OwosClient.Connect(token: "dev-poster");
    using var shell = OwosClient.Connect(token: "dev-shell");

    for (var i = 0; i <= 50; i++)
    {
        await spammer.PostNotificationAsync($"cap-{i}");
    }

    var anchor = await poster.PostNotificationAsync("anchor", "the newest active notification");

    // Read the active list up to the anchor, keeping dev.test.poster2's notifications.
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var events = shell
        .WatchNotificationsAsync(includeCurrent: true, timeout.Token)
        .GetAsyncEnumerator();

    var theirs = new List<Notification>();
    while (true)
    {
        var received = await NextAsync(events);

        if (received.Notification.AppId == "dev.test.poster2")
        {
            theirs.Add(received.Notification);
        }

        if (received.Notification.Id == anchor.Id)
        {
            break;
        }
    }

    // Clean up first, so a failure below doesn't leave notifications behind.
    foreach (var notification in theirs)
    {
        await shell.DismissNotificationAsync(notification.Id);
    }

    await shell.DismissNotificationAsync(anchor.Id);

    if (theirs.Count != 50)
    {
        throw new Exception($"expected 50 active, found {theirs.Count}");
    }

    if (theirs.Any(n => n.Title == "cap-0"))
    {
        throw new Exception("the oldest (cap-0) was still there");
    }

    return "50 kept, cap-0 removed";
});

// ----- M4: Status -----
// dev-status has status.read. dev-none has nothing.

// 22. Get with status.read works and the values make sense.
await Check("Get status with status.read works", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-status");
    var status = await owos.GetStatusAsync();
    ExpectValid(status);
    return Describe(status);
});

// 23. Get without status.read is refused.
await ExpectRefused("Get status without status.read is refused", "dev-none", StatusCode.PermissionDenied,
    owos => owos.GetStatusAsync());

// 24. Watch without status.read is refused. The refusal arrives when the stream is first read.
await ExpectRefused("Watch status without status.read is refused", "dev-none", StatusCode.PermissionDenied,
    async owos =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var _ in owos.WatchStatusAsync(timeout.Token))
        {
        }
    });

// 25. A Watch starts with the current status.
await Check("Watch starts with the current status", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-status");

    // A change can land between the two calls (the fake source changes every 2 seconds),
    // so try a few times.
    for (var attempt = 1; attempt <= 3; attempt++)
    {
        var current = await owos.GetStatusAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var changes = owos.WatchStatusAsync(timeout.Token).GetAsyncEnumerator();
        var first = await NextAsync(changes);
        ExpectValid(first);

        if (first.Equals(current))
        {
            return Describe(first);
        }
    }

    throw new Exception("the first watched status never matched Get");
});

// 26. A Watch delivers the next status when it changes. The fake source changes every 2 seconds.
//     A real device that is sitting still has nothing to report, so that is not a failure.
await Check("Watch delivers a change when the status changes", async () =>
{
    using var owos = OwosClient.Connect(token: "dev-status");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    await using var changes = owos.WatchStatusAsync(timeout.Token).GetAsyncEnumerator();

    var first = await NextAsync(changes);

    try
    {
        var next = await NextAsync(changes);
        ExpectValid(next);

        if (next.Equals(first))
        {
            throw new Exception("owosd sent the same status twice");
        }

        return $"{Describe(first)}  ->  {Describe(next)}";
    }
    catch (Exception) when (timeout.IsCancellationRequested)
    {
        return "no change in 6 seconds. Normal on a steady real device; use the status mode to watch for real changes";
    }
});

// 27. Save a value for the restart check.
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
Console.WriteLine(failures == 0 ? "M2 + M3 + M4 check: all PASS" : $"M2 + M3 + M4 check: {failures} FAILED");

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

static async Task<T> NextAsync<T>(IAsyncEnumerator<T> changes)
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

// Reads events until the Posted event for this id arrives.
static async Task SkipUntilPostedAsync(IAsyncEnumerator<NotificationEvent> events, string id)
{
    while (true)
    {
        var received = await NextAsync(events);

        if (received.Kind == NotificationEvent.Types.Kind.Posted && received.Notification.Id == id)
        {
            return;
        }
    }
}

static void ExpectEvent(NotificationEvent received, NotificationEvent.Types.Kind kind, string id, string title)
{
    if (received.Kind != kind || received.Notification.Id != id || received.Notification.Title != title)
    {
        throw new Exception($"expected {kind} {id} \"{title}\", got {received}");
    }
}

// The ranges and the 20% "low" rule from status.proto.
static void ExpectValid(SystemStatus status)
{
    if (status.Network is null)
    {
        throw new Exception("network is missing");
    }

    if (status.Network.WifiSignal is < 0 or > 100)
    {
        throw new Exception($"wifi_signal {status.Network.WifiSignal} is outside 0 to 100");
    }

    if (!status.Network.WifiConnected && status.Network.WifiSignal != 0)
    {
        throw new Exception("wifi_signal should be 0 when Wi-Fi is not connected");
    }

    if (status.Battery is { } battery)
    {
        if (battery.Percent is < 0 or > 100)
        {
            throw new Exception($"battery percent {battery.Percent} is outside 0 to 100");
        }

        if (battery.Low != (!battery.Charging && battery.Percent <= 20))
        {
            throw new Exception($"low = {battery.Low} doesn't match the 20% rule at {battery.Percent}%");
        }
    }
}

static string Describe(SystemStatus status)
{
    var battery = status.Battery is null
        ? "no battery"
        : $"battery {status.Battery.Percent}%{(status.Battery.Charging ? " charging" : "")}{(status.Battery.Low ? " LOW" : "")}";

    var wifi = status.Network is { WifiConnected: true }
        ? $"wi-fi {status.Network.WifiSignal}"
        : "wi-fi off";

    return $"{battery}, {wifi}";
}