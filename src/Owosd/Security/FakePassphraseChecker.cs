namespace Owosd.Security;

/// <summary>
/// A stand-in for PAM, used on Windows and in tests. It accepts one fixed passphrase:
/// "owos", or whatever the setting Owosd:Users:FakePassphrase says.
/// Never meant for a real device, so it logs a warning when owosd starts with it.
/// </summary>
public sealed class FakePassphraseChecker : IPassphraseChecker
{
    private readonly string _passphrase;

    public FakePassphraseChecker(IConfiguration configuration, ILogger<FakePassphraseChecker> logger)
    {
        _passphrase = configuration["Owosd:Users:FakePassphrase"] ?? "owos";

        logger.LogWarning(
            "Using the fake passphrase checker. Never run like this on a real device.");
    }

    public Task<bool> CheckAsync(string user, string passphrase, CancellationToken cancellationToken) =>
        Task.FromResult(string.Equals(passphrase, _passphrase, StringComparison.Ordinal));
}
