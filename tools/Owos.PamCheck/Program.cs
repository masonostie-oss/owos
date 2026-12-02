using System.Diagnostics;
using System.Text;
using Owosd.Security;

// Tries the real PAM passphrase check from the terminal (Linux only), the same way owosd will.
// Type your login passphrase to see RIGHT, a wrong one to see WRONG. An empty line quits.
// The passphrase is read hidden, is never printed, and never leaves this program.

if (!OperatingSystem.IsLinux())
{
    Console.WriteLine("This tool only works on Linux, because it talks to PAM.");
    return 1;
}

var user = Environment.UserName;
IPassphraseChecker checker = new PamPassphraseChecker();

Console.WriteLine($"Checking passphrases for the user \"{user}\" with the PAM service \"owos\".");
Console.WriteLine("Type a passphrase and press Enter. An empty line quits.");
Console.WriteLine();

while (true)
{
    var passphrase = ReadHidden("Passphrase (hidden): ");

    if (passphrase.Length == 0)
    {
        return 0;
    }

    var clock = Stopwatch.StartNew();

    try
    {
        var right = await checker.CheckAsync(user, passphrase, CancellationToken.None);
        Console.WriteLine(right
            ? $"  RIGHT  ({clock.ElapsedMilliseconds} ms)"
            : $"  WRONG  ({clock.ElapsedMilliseconds} ms)");
    }
    catch (Exception error)
    {
        // The check itself broke (PAM missing, bad setup). That is not "wrong".
        Console.WriteLine($"  ERROR  The check could not be done: {error.Message}");
        return 2;
    }

    Console.WriteLine();
}

static string ReadHidden(string prompt)
{
    Console.Write(prompt);
    var typed = new StringBuilder();

    while (true)
    {
        var key = Console.ReadKey(intercept: true);

        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return typed.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (typed.Length > 0)
            {
                typed.Length--;
            }
        }
        else if (!char.IsControl(key.KeyChar))
        {
            typed.Append(key.KeyChar);
        }
    }
}
