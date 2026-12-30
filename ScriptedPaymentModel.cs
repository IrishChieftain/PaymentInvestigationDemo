using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PaymentInvestigationDemo;

// OFFLINE MODEL FIXTURE
// This class replaces the remote LLM with predictable scripted responses.
// It does not use AI or make network calls. It lets us see the same agent
// loop and C# tools working without an API key.
internal sealed class ScriptedPaymentModel(string paymentId) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using JsonDocument body = JsonDocument.Parse(
            await request.Content!.ReadAsStringAsync(cancellationToken));
        JsonElement payload = body.RootElement;
        JsonElement input = payload.GetProperty("input");
        JsonElement choice = payload.GetProperty("tool_choice");

        if (choice.ValueKind == JsonValueKind.String && choice.GetString() == "none")
        {
            return Response(Message("The current policy does not permit a ledger lookup."));
        }

        JsonElement[] results = input.EnumerateArray()
            .Where(item => item.TryGetProperty("type", out var type) && type.GetString() == "function_call_output")
            .ToArray();

        // The fixture always asks for the summary first.
        if (results.Length == 0)
        {
            string firstTool = choice.ValueKind == JsonValueKind.Object
                ? choice.GetProperty("name").GetString()!
                : PaymentInvestigationAgent.SummaryTool;
            return Response(ToolCall(firstTool, paymentId, "summary"));
        }

        using JsonDocument summary = JsonDocument.Parse(results[0].GetProperty("output").GetString()!);
        int count = summary.RootElement.GetProperty("settled_captures").GetInt32();
        if (!summary.RootElement.GetProperty("found").GetBoolean())
        {
            return Response(Message("No record was found. There is insufficient evidence."));
        }
        if (count == 1)
        {
            return Response(Message("The ledger shows one settled capture."));
        }
        // For multiple captures, return a request for the details.
        // In live auto mode it is the actual model that makes this choice.
        if (results.Length == 1)
        {
            return Response(ToolCall(PaymentInvestigationAgent.CaptureTool, paymentId, "captures"));
        }

        using JsonDocument captures = JsonDocument.Parse(results[1].GetProperty("output").GetString()!);
        string ids = string.Join(", ", captures.RootElement.GetProperty("capture_ids")
            .EnumerateArray().Select(item => item.GetString()));
        return Response(Message($"Possible duplicate charge. The ledger shows {count} settled captures: {ids}."));
    }

    private static HttpResponseMessage Response(object item) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { status = "completed", output = new[] { item } }),
    };

    private static object Message(string text) => new
    {
        type = "message",
        role = "assistant",
        content = new[] { new { type = "output_text", text } },
    };

    // Return JSON shaped like an API function_call, so the real agent can
    // process it using the same code as it does for live API responses.
    private static object ToolCall(string name, string paymentId, string callId) => new
    {
        type = "function_call",
        name,
        call_id = callId,
        arguments = JsonSerializer.Serialize(new { payment_id = paymentId }),
    };
}
