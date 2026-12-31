using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Backupall;

/// <summary>
/// The keys of the app, each in a file of its own beside the database: one for the passwords of the servers, and the
/// age key of the backups.
/// </summary>
public sealed class Secrets
{
    private readonly byte[] _key;

    public string BackupKeyFile { get; }
    public string BackupKey { get; }
    public string BackupRecipient { get; }

    public Secrets(Options options)
    {
        Directory.CreateDirectory(options.DataFolder);
        var file = Path.Combine(options.DataFolder, "secret.key");
        if (!File.Exists(file)) WritePrivate(file, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        _key = Convert.FromBase64String(File.ReadAllText(file).Trim());

        BackupKeyFile = Path.Combine(options.DataFolder, "backup.key");
        if (!File.Exists(BackupKeyFile)) WritePrivate(BackupKeyFile, Read("age-keygen"));
        BackupKey = File.ReadLines(BackupKeyFile).First(l => l.StartsWith("AGE-SECRET-KEY-", StringComparison.Ordinal));
        BackupRecipient = Read("age-keygen", "-y", BackupKeyFile).Trim();
    }

    public string Protect(string text)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(text);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, tag.Length);
        aes.Encrypt(nonce, plain, cipher, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public string Unprotect(string text)
    {
        var all = Convert.FromBase64String(text);
        var plain = new byte[all.Length - 28];
        using var aes = new AesGcm(_key, 16);
        try { aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), plain); }
        catch (CryptographicException e) { throw new UserError("Das Passwort des Servers lässt sich nicht lesen, weil secret.key nicht dazu passt. Bitte neu eingeben.", e); }
        return Encoding.UTF8.GetString(plain);
    }

    private static void WritePrivate(string file, string text)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
        using var writer = new StreamWriter(new FileStream(file, options));
        writer.Write(text);
    }

    private static string Read(string command, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(command, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"{command} failed with exit code {process.ExitCode}.");
    }
}
