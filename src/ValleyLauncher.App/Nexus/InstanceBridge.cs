using System.IO;
using System.IO.Pipes;
using System.Text;

namespace ValleyLauncher.App.Nexus;

/// <summary>
/// Per-user named-pipe bridge: a second launch that receives an nxm:// link forwards it to the
/// window that is already open instead of starting a duplicate instance.
/// </summary>
internal sealed class InstanceBridge : IDisposable
{
    private const int MaxMessageLength = 4096;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);
    private readonly CancellationTokenSource _cts = new();
    private readonly Mutex? _ownership;

    private InstanceBridge(Mutex? ownership)
    {
        _ownership = ownership;
    }

    public static string PipeName => "ValleyLauncher.Nxm." + Sanitize(Environment.UserName);

    public static InstanceBridge Start(Func<string, Task> onMessage)
    {
        Mutex? ownership = null;
        try
        {
            var mutex = new Mutex(initiallyOwned: false, name: "Local\\ValleyLauncher.PipeOwner." + Sanitize(Environment.UserName));
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (acquired)
            {
                ownership = mutex;
            }
            else
            {
                mutex.Dispose();
                return new InstanceBridge(null);
            }
        }
        catch (Exception)
        {
            // Mutex creation failed; fall through conservatively without starting a duplicate listener.
            return new InstanceBridge(null);
        }

        var bridge = new InstanceBridge(ownership);
        _ = bridge.LoopAsync(onMessage);
        return bridge;
    }

    public static bool TrySend(string message, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(Math.Max(50, (int)timeout.TotalMilliseconds));
            var bytes = Encoding.UTF8.GetBytes(message + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception)
        {
            // No running instance, a different user, or the pipe is busy: start normally.
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Shutting down anyway.
        }

        _cts.Dispose();

        if (_ownership is not null)
        {
            try
            {
                _ownership.ReleaseMutex();
            }
            catch
            {
                // May be disposed on another thread; closing the handle still releases the mutex.
            }

            _ownership.Dispose();
        }
    }

    private async Task LoopAsync(Func<string, Task> onMessage)
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                var message = await ReadLineAsync(server, _cts.Token);
                if (!string.IsNullOrWhiteSpace(message))
                {
                    await onMessage(message);
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // Client connected but did not send a complete line within ReadTimeout; drop and continue.
            }
            catch (IOException)
            {
                // A client disappeared halfway; accept the next one.
            }
            catch (Exception)
            {
                try
                {
                    await Task.Delay(250, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            try
            {
                await Task.Delay(40, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ReadTimeout);

        var buffer = new byte[256];
        using var memory = new MemoryStream();
        while (memory.Length < MaxMessageLength)
        {
            var read = await stream.ReadAsync(buffer, timeoutCts.Token);
            if (read <= 0)
            {
                break;
            }

            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            if (newline >= 0)
            {
                memory.Write(buffer, 0, newline);
                break;
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.ToArray()).Trim();
    }

    private static string Sanitize(string value)
    {
        var chars = value.Where(char.IsLetterOrDigit).ToArray();
        return chars.Length == 0 ? "default" : new string(chars);
    }
}
