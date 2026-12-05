using System.IO;
using System.IO.Pipes;
using System.Text;

namespace HeyGenda.Core;

/// <summary>
/// Opening a link while the app already runs (an invitation from the Web join page): the new process hands the link to
/// the running one over a named pipe that only the same Windows user can open (PipeOptions.CurrentUserOnly), then exits,
/// so the same data is never opened twice. The running app only accepts invitation links (SharedInviteLink) and shows
/// the invitation; nothing is joined without the person choosing.
/// </summary>
public static class LinkForwarding
{
    private static string DefaultName => $"HeyGenda-links-{BuildEnvironment.Name}-{Environment.UserName}";

    /// <summary>True when a running app took the link.</summary>
    public static bool TryHandOver(string link, string? pipeName = null, int timeoutMs = 1500)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName ?? DefaultName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(link);
            pipe.Write(bytes);
            pipe.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false; // no app running (or another user's): this process opens it
        }
    }

    /// <summary>Listens for links from later processes for as long as the app runs.</summary>
    public static void Listen(Action<string> onLink, CancellationToken stop, string? pipeName = null)
    {
        var name = pipeName ?? DefaultName;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(stop);
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var link = (await reader.ReadToEndAsync(stop)).Trim();
                    if (link.Length is > 0 and < 2048)
                        onLink(link);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(500, CancellationToken.None); // another instance holds the name for a moment
                }
            }
        }, stop);
    }
}
