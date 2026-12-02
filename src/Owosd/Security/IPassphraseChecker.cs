namespace Owosd.Security;

/// <summary>
/// Checks a user's passphrase. The Users service calls this when an app asks to unlock the device.
/// On Linux the real checker asks PAM; on Windows (development) a fake one is used.
/// Nothing that implements this may store the passphrase or write it to a log.
/// </summary>
public interface IPassphraseChecker
{
    /// <summary>
    /// True if the passphrase is right for this user. A wrong passphrase is false, not an error.
    /// Throws if the check could not be done at all (for example PAM is missing or broken),
    /// so that a broken system is never mistaken for a wrong passphrase.
    /// The cancellation token only stops a check that has not started yet; a check already
    /// running is allowed to finish.
    /// </summary>
    Task<bool> CheckAsync(string user, string passphrase, CancellationToken cancellationToken);
}
