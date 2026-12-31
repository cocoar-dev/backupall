using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Backupall;

public sealed record Command(string File, IReadOnlyList<string> Arguments, string? Password = null, IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>Runs commands of which each reads what the one before writes. Fails when any of them fails.</summary>
public static class Pipeline
{
    public static async Task Run(IReadOnlyList<Command> commands, Stream? input, Stream? output, CancellationToken ct)
    {
        var stages = new List<Stage>();
        try
        {
            foreach (var command in commands) stages.Add(new Stage(command));
            using var stop = ct.Register(() => stages.ForEach(s => s.Kill()));

            var copies = new List<Task> { Feed(input, stages[0], null, ct) };
            for (var i = 1; i < stages.Count; i++) copies.Add(Feed(stages[i - 1].Output, stages[i], stages[i - 1], ct));
            copies.Add(Drain(stages, output, ct));

            Exception? copyFailure = null;
            try { await Task.WhenAll(copies); }
            catch (Exception e) { copyFailure = e; stages.ForEach(s => s.Kill()); }
            foreach (var stage in stages) await stage.Process.WaitForExitAsync(CancellationToken.None);

            ct.ThrowIfCancellationRequested();
            if (copyFailure is not null) throw new UserError($"Schreiben oder Lesen ist fehlgeschlagen: {copyFailure.Message}", copyFailure);
            if (stages.FirstOrDefault(s => s.Process.ExitCode != 0 && !s.Killed) is { } failed)
                throw new UserError($"{Path.GetFileName(failed.Name)}: {await failed.Errors() ?? $"Exit-Code {failed.Process.ExitCode}"}");
        }
        finally
        {
            foreach (var stage in stages) stage.Dispose();
        }
    }

    /// <summary>A command may end before it read everything. Whoever still writes to it is stopped then.</summary>
    private static async Task Feed(Stream? from, Stage to, Stage? writer, CancellationToken ct)
    {
        await using var stdin = to.Process.StandardInput.BaseStream;
        if (from is null) return;
        var buffer = new byte[128 * 1024];
        while (true)
        {
            var read = await from.ReadAsync(buffer, ct);
            if (read == 0) return;
            try { await stdin.WriteAsync(buffer.AsMemory(0, read), ct); }
            catch (IOException)
            {
                writer?.Kill();
                return;
            }
        }
    }

    private static async Task Drain(List<Stage> stages, Stream? output, CancellationToken ct) =>
        await stages[^1].Output.CopyToAsync(output ?? Stream.Null, 128 * 1024, ct);

    private sealed class Stage : IDisposable
    {
        private readonly Task<string> _errors;

        public Stage(Command command)
        {
            Name = command.File;
            var start = new ProcessStartInfo(command.File, command.Arguments)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            start.Environment["LC_ALL"] = "C.UTF-8";
            if (command.Password is not null) start.Environment["PGPASSWORD"] = command.Password;
            foreach (var (name, value) in command.Environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
            try { Process = Process.Start(start)!; }
            catch (Win32Exception e) { throw new UserError($"{command.File} lässt sich nicht starten: {e.Message}", e); }
            _errors = ReadTail(Process.StandardError);
        }

        public string Name { get; }
        public Process Process { get; }
        public Stream Output => Process.StandardOutput.BaseStream;
        public bool Killed { get; private set; }

        public void Kill()
        {
            if (Process.HasExited) return;
            Killed = true;
            try { Process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* It ended by itself meanwhile. */ }
        }

        public async Task<string?> Errors() => await _errors is { Length: > 0 } text ? text : null;

        public void Dispose()
        {
            Kill();
            Process.Dispose();
        }

        private static async Task<string> ReadTail(StreamReader reader)
        {
            var lines = new Queue<string>();
            while (await reader.ReadLineAsync() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > 8) lines.Dequeue();
            }
            return string.Join('\n', lines).Trim();
        }
    }
}

/// <summary>Counts and hashes what passes through.</summary>
public sealed class MeteredStream(Stream inner, Action<long>? progress = null) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public long Count { get; private set; }
    public string Sha256() => Convert.ToHexStringLower(_hash.GetCurrentHash());

    private void Meter(ReadOnlySpan<byte> bytes)
    {
        _hash.AppendData(bytes);
        Count += bytes.Length;
        progress?.Invoke(Count);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var read = await inner.ReadAsync(buffer, ct);
        Meter(buffer.Span[..read]);
        return read;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        await inner.WriteAsync(buffer, ct);
        Meter(buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override bool CanRead => inner.CanRead;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => Count; set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _hash.Dispose(); inner.Dispose(); }
        base.Dispose(disposing);
    }
}
