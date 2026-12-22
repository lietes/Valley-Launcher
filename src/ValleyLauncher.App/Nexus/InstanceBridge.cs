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
    private readonly CancellationTokenSource _cts = new();

    private InstanceBridge()
    {
    }

    public static string PipeName => "ValleyLauncher.Nxm." + Sanitize(Environment.UserName);

    public static InstanceBridge Start(Func<string, Task> onMessage)
    {
        var bridge = new InstanceBridge();
        _ = bridge.LoopAsync(onMessage);
        return bridge;
    }

    public static bool TrySend(string message, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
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
                    PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(_cts.Token);
                var message = await ReadLineAsync(server, _cts.Token);
                if (!string.IsNullOrWhiteSpace(message))
                {
                    await onMessage(message);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // A client disappeared halfway; accept the next one.
            }
            catch (Exception)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }

            await Task.Delay(40).ConfigureAwait(false);
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[256];
        using var memory = new MemoryStream();
        while (memory.Length < MaxMessageLength)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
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
