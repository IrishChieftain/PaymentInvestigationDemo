using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace PaymentInvestigationDemo;

// THE AGENT
// This class coordinates the investigation: it sends instructions and tools to
// the model, executes permitted tool requests and returns the model's report.
//
// Microsoft Agent Framework provides workflow.AsAIAgent() for a different
// situation. Imagine a workflow with predefined steps and an if statement.
// AsAIAgent() wraps that workflow so calling code can use the AIAgent API.
// The workflow still follows its existing steps. It doesn't give the model
// new decision-making powers by itself.
//
// This demo implements its agent loop directly in C#. It does not depend on
// Microsoft Agent Framework or call workflow.AsAIAgent().
internal sealed class PaymentInvestigationAgent(HttpClient http, string model)
{
    // TOOLS
    // These names identify the two read-only lookups the model may request.
    // The actual C# implementation is ReadLedger(), near the end of this class.
    public const string SummaryTool = "get_payment_summary";
    public const string CaptureTool = "get_capture_details";

    // C# sets a limit on the number of model requests in one investigation.
    private const int MaxModelCalls = 3;

    // INSTRUCTIONS
    // Plain-English guidance tells the model what it should accomplish.
    // Application code separately checks that tool requests are permitted.
    private const string Instructions = """
        Investigate whether the specified synthetic payment had multiple settled captures.
        Use ledger evidence. An authorization is distinct from a settled capture.
        The summary gives the capture count. If there are multiple captures, get
        the capture details and include the capture IDs in your report.
        If no record is found, report insufficient evidence.
        Return a concise report for a support engineer. Use only registered tools.
        """;

    // Tool descriptions tell the model what functionality is available and
    // DescribeTool supplies the required input schema. The model receives JSON
    // descriptions, not the actual C# methods.
    private static readonly object[] Tools =
    [
        DescribeTool(SummaryTool, "Returns whether the payment exists and its settled capture count."),
        DescribeTool(CaptureTool, "Returns the IDs of settled captures for a payment."),
    ];

    public async Task<string> RunAsync(string paymentId, string policy)
    {
        // Start the model's input history with the task to investigate.
        // This is a console application; no chat interface is necessary.
        var input = new List<JsonElement>
        {
            JsonSerializer.SerializeToElement(new
            {
                role = "user",
                content = $"Investigate synthetic payment {paymentId}. Were there multiple settled captures?",
            }),
        };
        // Remember which tools ran so the agent can reject repeated requests.
        var executedTools = new HashSet<string>(StringComparer.Ordinal);

        // THE AGENT LOOP
        // 1. Ask the model what to do next.
        // 2. If it requests a tool, validate and run that tool in C#.
        // 3. Send the tool result back to the model and repeat.
        // 4. If the model returns a final answer, finish the investigation.
        for (int step = 0; step < MaxModelCalls; step++)
        {
            // Tool choice controls how much discretion the model has.
            // auto: the model may choose either tool or return an answer.
            // require-summary: C# forces the first lookup, then allows auto.
            // none: the model cannot request a tool.
            bool requireSummary = step == 0 && policy == "require-summary";
            object toolChoice = requireSummary
                ? new { type = "function", name = SummaryTool }
                : policy == "none" ? "none" : "auto";

            // THE MODEL (LLM)
            // Send the task, instructions, tool descriptions and policy to
            // OpenAI's Responses API (or the local scripted handler offline).
            // The model decides whether to request a function or answer.
            using HttpResponseMessage response = await http.PostAsJsonAsync(
                "https://api.openai.com/v1/responses",
                new
                {
                    model,
                    instructions = Instructions,
                    input,
                    tools = Tools,
                    tool_choice = toolChoice,
                    parallel_tool_calls = false, // At most one tool request per model response.
                    store = false, // Keep the input history in our application.
                    // Retain opaque reasoning state for models that return it.
                    include = new[] { "reasoning.encrypted_content" },
                });
            await EnsureSuccessfulApiResponseAsync(response);

            using JsonDocument document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync());
            JsonElement root = document.RootElement;
            if (root.GetProperty("status").GetString() != "completed")
            {
                throw new InvalidOperationException("The model response did not complete.");
            }

            JsonElement output = root.GetProperty("output");
            // A function_call is a request from the model to run a tool.
            // It is still only data; no C# method has executed yet.
            JsonElement[] requests = output.EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == "function_call")
                .ToArray();

            // C# enforces the tool-choice policy independently of the model.
            if (requests.Length > 1 || (policy == "none" && requests.Length > 0))
            {
                throw new InvalidOperationException("Tool requests exceeded the configured policy.");
            }

            if (requireSummary && (requests.Length != 1 ||
                requests[0].GetProperty("name").GetString() != SummaryTool))
            {
                throw new InvalidOperationException("The required summary lookup was not requested.");
            }

            // With no tool requested, the agent has reached a final response.
            // If it never ran a lookup, we cannot report ledger evidence.
            if (requests.Length == 0)
            {
                return executedTools.Count == 0
                    ? "Insufficient evidence. No ledger tool ran."
                    : ReadReport(output);
            }

            // Keep all returned items, including reasoning items, in their original order.
            input.AddRange(output.EnumerateArray().Select(item => item.Clone()));
            JsonElement request = requests[0];
            string name = request.GetProperty("name").GetString()
                ?? throw new InvalidOperationException("Missing tool name.");
            string callId = request.GetProperty("call_id").GetString()
                ?? throw new InvalidOperationException("Missing tool call ID.");
            using JsonDocument arguments = JsonDocument.Parse(request.GetProperty("arguments").GetString() ?? "{}");

            // GUARDRAILS
            // Check the tool name, the permitted payment and repeated calls.
            // The model cannot execute arbitrary methods or issue refunds.
            if (name is not (SummaryTool or CaptureTool) ||
                arguments.RootElement.GetProperty("payment_id").GetString() != paymentId ||
                !executedTools.Add(name))
            {
                throw new InvalidOperationException("A tool request used an unregistered tool, an out-of-scope payment ID, or a repeated lookup.");
            }

            // TOOL EXECUTION
            // Our application executes the approved C# lookup. The console
            // logs the actual tool and result so we can see what happened.
            string result = ReadLedger(name, paymentId);
            Console.WriteLine($"  Step {step + 1} | {name}({paymentId}) | {result}");
            // Link the tool result to the model's original request. On the
            // next iteration, the model receives this result and can decide
            // what to do next. call_id identifies that specific request.
            input.Add(JsonSerializer.SerializeToElement(new
            {
                type = "function_call_output",
                call_id = callId,
                output = result,
            }));
        }

        throw new InvalidOperationException("The investigation reached its model-call limit.");
    }

    // API failures should provide the HTTP result and API-specific details
    // without exposing credentials or the full response body.
    private static async Task EnsureSuccessfulApiResponseAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string? code = null;
        string? type = null;

        try
        {
            using JsonDocument document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync());
            JsonElement root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind == JsonValueKind.Object)
            {
                code = ReadStringProperty(error, "code");
                type = ReadStringProperty(error, "type");
            }
        }
        catch (JsonException)
        {
            // Some API or network intermediaries can return non-JSON error bodies.
        }

        string status = $"HTTP {(int)response.StatusCode}";

        if (IsIdentifierLike(code))
        {
            status += $". Error code: {code}";
        }
        else if (IsIdentifierLike(type))
        {
            status += $". Error type: {type}";
        }

        throw new InvalidOperationException($"The OpenAI API request failed. {status}.");
    }

    private static bool IsIdentifierLike(string? value)
    {
        return value is { Length: > 0 and <= 64 } &&
            value.All(character =>
                character is >= 'A' and <= 'Z' or
                >= 'a' and <= 'z' or
                >= '0' and <= '9' or
                '_');
    }

    private static string? ReadStringProperty(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) &&
            value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    // Extract the report from the model response. This demo checks that the
    // report contains text; production code would also validate its findings.
    private static string ReadReport(JsonElement output)
    {
        var parts = output.EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "message")
            .SelectMany(item => item.GetProperty("content").EnumerateArray())
            .Where(part => part.GetProperty("type").GetString() == "output_text")
            .Select(part => part.GetProperty("text").GetString());
        string report = string.Join(Environment.NewLine, parts).Trim();
        return report.Length > 0 ? report
            : throw new InvalidOperationException("The model returned no investigation report.");
    }

    // Describe a tool as a JSON-compatible object. The model sees the name,
    // description and a schema requiring a single payment_id argument.
    private static object DescribeTool(string name, string description) => new
    {
        type = "function",
        name,
        description,
        strict = true,
        parameters = new
        {
            type = "object",
            properties = new { payment_id = new { type = "string" } },
            required = new[] { "payment_id" },
            additionalProperties = false,
        },
    };

    // This is the real C# tool implementation in the demo.
    // It uses synthetic sample data, with no database or payment API.
    // A production version could use SQL Server or a provider's read-only API.
    private static string ReadLedger(string name, string paymentId)
    {
        string[] captures = paymentId switch
        {
            "PAY-104" => ["CAP-104-A"],
            "PAY-207" => ["CAP-207-A", "CAP-207-B"],
            _ => [],
        };

        return name == SummaryTool
            ? JsonSerializer.Serialize(new { found = captures.Length > 0, settled_captures = captures.Length })
            : JsonSerializer.Serialize(new { capture_ids = captures });
    }
}
