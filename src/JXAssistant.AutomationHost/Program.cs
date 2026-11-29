using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.Automation;

namespace JXAssistant.AutomationHost;

internal static class Program
{
    [MTAThread]
    private static int Main(string[] arguments)
    {
        var nonce = Guid.Empty; UiReply reply;
        try
        {
            if (arguments.Length != 0) return 2;
            Console.InputEncoding = new UTF8Encoding(false, true); Console.OutputEncoding = new UTF8Encoding(false, true);
            var input = new StringBuilder(); var buffer = new char[4096]; int count;
            while ((count = Console.In.Read(buffer, 0, buffer.Length)) > 0)
            { if (input.Length + count > UiProtocol.MaximumRequest) throw new UiException(UiFailure.Limit); input.Append(buffer, 0, count); }
            var call = JsonSerializer.Deserialize<UiCall>(input.ToString(), UiProtocol.Json) ?? throw new UiException(UiFailure.InvalidRequest);
            nonce = call.Nonce;
            if (nonce == Guid.Empty || call.OwnerProcessId <= 0 || !Enum.IsDefined(call.Operation)) throw new UiException(UiFailure.InvalidRequest);
            var worker = new UiWorker(call.OwnerProcessId);
            reply = call.Operation switch
            {
                UiWorkerOperation.FindWindows when call.Window is null && call.Plan is null && call.Step is null => new(nonce, true, Windows: worker.FindWindows(call.ProcessFilter)),
                UiWorkerOperation.Inspect when call.Window is not null && call.Plan is null && call.Step is null => new(nonce, true, Tree: worker.Inspect(call.Window)),
                UiWorkerOperation.Prepare when call.Window is not null && call.Plan is not null && call.Step is null => new(nonce, true, Prepared: worker.Prepare(call.Window, call.Plan)),
                UiWorkerOperation.Execute when call.Window is not null && call.Step is not null && call.Plan is null => new(nonce, true, Outcome: worker.Execute(call.Window, call.Step)),
                _ => throw new UiException(UiFailure.InvalidRequest)
            };
        }
        catch (UiException error) { reply = new(nonce, false, error.Failure); }
        catch (Exception error) when (error is not OutOfMemoryException) { reply = new(nonce, false, UiFailure.Unavailable); }
        var output = JsonSerializer.Serialize(reply, UiProtocol.Json);
        if (output.Length > UiProtocol.MaximumResponse) output = JsonSerializer.Serialize(new UiReply(nonce, false, UiFailure.Limit), UiProtocol.Json);
        Console.Out.Write(output); return 0;
    }
}
