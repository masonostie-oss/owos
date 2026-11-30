using Owos.Sdk;

try
{
    using var owos = OwosClient.Connect();
    var info = await owos.GetSystemInfoAsync();

    Console.WriteLine($"Connected to {owos.SocketPath}");
    Console.WriteLine($"{info.OsName} {info.OsVersion}");
    Console.WriteLine($"API level: {info.ApiLevel}");
    Console.WriteLine($"owosd: {info.DaemonVersion}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Failed: {ex.Message}");
    return 1;
}