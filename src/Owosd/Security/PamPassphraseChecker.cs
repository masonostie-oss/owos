using System.Runtime.InteropServices;
using System.Text;

namespace Owosd.Security;

/// <summary>
/// Checks a passphrase with PAM, the Linux login system. It asks the PAM service named "owos",
/// which is the file /etc/pam.d/owos (the copy in this repo is system/etc/pam.d/owos).
/// Linux only: it calls libpam directly, so it must never be created on Windows.
///
/// How PAM works, in short: pam_start opens a conversation for a user, pam_authenticate
/// runs the checks in /etc/pam.d/owos, and while it runs PAM calls back ("what is the
/// password?"). The callback below answers with the passphrase. Then pam_end closes it.
///
/// The passphrase is never logged. A .NET string cannot be wiped from memory, so it stays
/// until the garbage collector reuses the space; the copies PAM makes are wiped by PAM.
/// </summary>
public sealed class PamPassphraseChecker : IPassphraseChecker
{
    // The PAM service name. PAM reads /etc/pam.d/owos for it.
    private const string ServiceName = "owos";
    private const string PamLibrary = "libpam.so.0";

    // PAM return codes (from <security/_pam_types.h>).
    private const int PamSuccess = 0;
    private const int PamAuthErr = 7;      // wrong passphrase
    private const int PamMaxTries = 8;     // PAM itself says too many wrong tries
    private const int PamUserUnknown = 10; // no such user
    private const int PamConvErr = 19;     // the conversation callback failed

    private const int PamSilent = 0x8000;  // flag: no messages from PAM

    // PAM message kinds that ask a question, i.e. want the password typed.
    private const int PamPromptEchoOff = 1;
    private const int PamPromptEchoOn = 2;

    // PAM never sends more than 32 messages at once, and replies are 512 bytes at most.
    private const int MaxMessages = 32;
    private const int MaxPassphraseBytes = 512;

    // struct pam_response { char *resp; int resp_retcode; } is two pointers wide
    // once padding is counted (16 bytes on 64-bit).
    private static readonly int ResponseSize = IntPtr.Size * 2;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConversationCallback(
        int messageCount, IntPtr messages, IntPtr responses, IntPtr appData);

    [DllImport(PamLibrary, EntryPoint = "pam_start", CharSet = CharSet.Ansi)]
    private static extern int PamStart(string service, string user, IntPtr conversation, out IntPtr handle);

    [DllImport(PamLibrary, EntryPoint = "pam_authenticate")]
    private static extern int PamAuthenticate(IntPtr handle, int flags);

    [DllImport(PamLibrary, EntryPoint = "pam_end")]
    private static extern int PamEnd(IntPtr handle, int status);

    public Task<bool> CheckAsync(string user, string passphrase, CancellationToken cancellationToken)
    {
        // An empty or huge passphrase is simply wrong; don't bother PAM with it.
        if (passphrase.Length == 0 || Encoding.UTF8.GetByteCount(passphrase) > MaxPassphraseBytes)
        {
            return Task.FromResult(false);
        }

        // pam_authenticate blocks (a wrong passphrase takes about 2 seconds, on purpose),
        // so it runs on its own thread and never holds up a gRPC call thread.
        return Task.Run(() => Authenticate(user, passphrase), cancellationToken);
    }

    private static bool Authenticate(string user, string passphrase)
    {
        // The callback is called from native code, so we hand it the passphrase through a
        // GCHandle, and keep the delegate alive until PAM is finished with it.
        var secret = GCHandle.Alloc(passphrase);
        var callback = new ConversationCallback(Converse);

        // struct pam_conv { conv function; appdata pointer; }
        var conversation = Marshal.AllocHGlobal(IntPtr.Size * 2);
        var pamHandle = IntPtr.Zero;
        var status = PamSuccess;

        try
        {
            Marshal.WriteIntPtr(conversation, 0, Marshal.GetFunctionPointerForDelegate(callback));
            Marshal.WriteIntPtr(conversation, IntPtr.Size, GCHandle.ToIntPtr(secret));

            status = PamStart(ServiceName, user, conversation, out pamHandle);
            if (status != PamSuccess)
            {
                throw new InvalidOperationException($"pam_start failed with code {status}.");
            }

            // Only the passphrase check. The account checks (expired password and so on)
            // belong to a real login, not to a lock screen.
            status = PamAuthenticate(pamHandle, PamSilent);

            return status switch
            {
                PamSuccess => true,
                PamAuthErr or PamMaxTries or PamUserUnknown => false,
                _ => throw new InvalidOperationException($"pam_authenticate failed with code {status}."),
            };
        }
        finally
        {
            if (pamHandle != IntPtr.Zero)
            {
                PamEnd(pamHandle, status);
            }

            Marshal.FreeHGlobal(conversation);
            secret.Free();
            GC.KeepAlive(callback);
        }
    }

    /// <summary>
    /// PAM calls this when it needs an answer. Every question gets the passphrase;
    /// plain information or error text needs no answer.
    /// Native code is calling, so nothing may be thrown out of here.
    /// </summary>
    private static int Converse(int messageCount, IntPtr messages, IntPtr responses, IntPtr appData)
    {
        try
        {
            if (messageCount <= 0 || messageCount > MaxMessages)
            {
                return PamConvErr;
            }

            if (GCHandle.FromIntPtr(appData).Target is not string passphrase)
            {
                return PamConvErr;
            }

            // PAM frees this array and every reply string with free(), so they must come from
            // malloc. On Linux, Marshal.AllocCoTaskMem and Marshal.StringToCoTaskMemUTF8 are malloc.
            var size = messageCount * ResponseSize;
            var replies = Marshal.AllocCoTaskMem(size);

            for (var i = 0; i < size; i++)
            {
                Marshal.WriteByte(replies, i, 0); // no reply, and retcode 0, until filled in
            }

            for (var i = 0; i < messageCount; i++)
            {
                // messages is an array of pointers to struct pam_message { int style; char *text; }.
                var message = Marshal.ReadIntPtr(messages, i * IntPtr.Size);
                var style = Marshal.ReadInt32(message);

                if (style == PamPromptEchoOff || style == PamPromptEchoOn)
                {
                    Marshal.WriteIntPtr(
                        replies, i * ResponseSize, Marshal.StringToCoTaskMemUTF8(passphrase));
                }
            }

            Marshal.WriteIntPtr(responses, replies);
            return PamSuccess;
        }
        catch
        {
            return PamConvErr;
        }
    }
}
