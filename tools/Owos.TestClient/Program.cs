using Grpc.Core;
using Owos.Api.Dev;
using Owos.Sdk;

// M2 check. Start owosd in Development mode first:
//   dotnet run --project src/Owosd -- --environment Development
// Then run this. Every line should say PASS.

var failures = 0;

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
await ExpectRefused("Ping without the permission is refused", "dev-none", StatusCode.PermissionDenied);

// 4. A made-up token is refused with Unauthenticated.
await ExpectRefused("Ping with a fake token is refused", "not-a-real-token", StatusCode.Unauthenticated);

Console.WriteLine();
Console.WriteLine(failures == 0 ? "M2 check: all PASS" : $"M2 check: {failures} FAILED");
return failures == 0 ? 0 : 1;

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

async Task ExpectRefused(string name, string token, StatusCode expected)
{
    try
    {
        using var owos = OwosClient.Connect(token: token);
        await new DevCheck.DevCheckClient(owos.CallInvoker).PingAsync(new PingRequest());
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