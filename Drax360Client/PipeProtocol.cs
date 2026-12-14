using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DraxClient
{
    /// <summary>
    /// Shared framing helpers for the named-pipe protocol with the DraxTechnology
    /// service. The service substitutes <see cref="EmptyResult"/> for a genuinely
    /// empty response, because a zero-length payload is a zero-length message that
    /// PipeTransmissionMode.Message cannot frame reliably. Every client pipe reader
    /// routes its decoded response through <see cref="Decode"/> so the sentinel is
    /// mapped back to "" transparently.
    /// </summary>
    internal static class PipeProtocol
    {
        // Must stay byte-for-byte identical to kpipeemptyresult on the service.
        // Control-char delimited so it can never collide with a real setting value.
        public const string EmptyResult = "\u0001EMPTY\u0001";

        // One send/return pipe pair per service instance (1..4) so side-by-side
        // Drax360Service installs don't cross-talk. Suffixed with Program.InstanceNumber,
        // which is set once at startup from the "--instance" launch argument.
        public static string SendPipeName => $"DraxTechnologyPipeSend{Program.InstanceNumber}";
        public static string ReturnPipeName => $"DraxTechnologyPipeReturn{Program.InstanceNumber}";

        /// <summary>Map the service's empty-response sentinel back to an empty string.</summary>
        public static string Decode(string raw) => raw == EmptyResult ? "" : raw;

        // How long a form waits for the service to answer a command.  Every
        // read used to wait for ever, on the UI thread, so one unanswered
        // command froze the client: its windows (opened from AMX's
        // Engineer/Inspire menu) then never appeared until it was restarted
        // (Chubb site, 2026-12-14).  The service answers in milliseconds;
        // this is generous on purpose.
        public const int ReplyTimeoutMs = 15000;

        /// <summary>
        /// Send one command to the service and return its decoded answer.
        /// Throws TimeoutException if the service does not connect or answer in time.
        /// </summary>
        public static async Task<string> SendAsync(string message, int connectTimeoutMs = 5000)
        {
            using var pipe = new NamedPipeClientStream(".", SendPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(connectTimeoutMs).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;

            byte[] ba = Encoding.Default.GetBytes(message);
            await pipe.WriteAsync(ba, 0, ba.Length).ConfigureAwait(false);

            byte[] reply = await ReadMessageAsync(pipe, ReplyTimeoutMs).ConfigureAwait(false);
            string response = Decode(Encoding.Default.GetString(reply));
            Console.WriteLine("Response received from Send server: " + response);
            return response;
        }

        /// <summary>
        /// Read one pipe message, giving up after timeoutMs (TimeoutException).
        /// The pipe must be opened with PipeOptions.Asynchronous so the read really stops.
        /// </summary>
        public static async Task<byte[]> ReadMessageAsync(PipeStream pipe, int timeoutMs)
        {
            if (!pipe.IsConnected) return Array.Empty<byte>();
            using var cts = new CancellationTokenSource(timeoutMs);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[2048];
            try
            {
                do
                {
                    int read = await pipe.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                    if (read == 0) break; // far end closed
                    ms.Write(buffer, 0, read);
                }
                while (!pipe.IsMessageComplete);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"No answer on the pipe within {timeoutMs / 1000} s");
            }
            return ms.ToArray();
        }
    }
}
