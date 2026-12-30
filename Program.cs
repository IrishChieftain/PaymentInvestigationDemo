using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace PaymentInvestigationDemo;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // The model is the LLM that interprets the task and can request tools.
        // By default, we use a local scripted model so the demo runs with no API key.
        // Pass --live to send requests to an actual model through OpenAI's Responses API.
        bool live = args.FirstOrDefault() == "--live";
        string[] options = live ? args[1..] : args;
        string paymentId = options.ElementAtOrDefault(0) ?? "PAY-207";
        string policy = options.ElementAtOrDefault(1) ?? "auto";

        if (options.Length > 2 ||
            paymentId is not ("PAY-104" or "PAY-207" or "PAY-999") ||
            policy is not ("auto" or "none" or "require-summary"))
        {
            Console.Error.WriteLine("Usage: dotnet run -- [--live] [PAY-104|PAY-207|PAY-999] [auto|none|require-summary]");
            return 2;
        }

        // Keep credentials and the model ID outside our code and Git repository.
        string? apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        string? liveModel = Environment.GetEnvironmentVariable("OPENAI_MODEL");

        if (live && (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(liveModel)))
        {
            Console.Error.WriteLine("Set OPENAI_API_KEY and OPENAI_MODEL to run in live mode.");
            return 2;
        }

        // The same agent runs in both modes. Only its source of model responses changes.
        // Offline mode substitutes a local HTTP handler for the remote model service.
        using HttpClient http = live ? new HttpClient() : new HttpClient(new ScriptedPaymentModel(paymentId));
        http.Timeout = TimeSpan.FromSeconds(30);
        if (live)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        Console.WriteLine($"Payment: {paymentId} | Policy: {policy} | Model: {(live ? "Live Responses API" : "Scripted fixture")}");
        // This is the agent: a C# object that manages the task, its tools and the loop.
        var agent = new PaymentInvestigationAgent(http, live ? liveModel! : "scripted-fixture");

        try
        {
            // Start the investigation. RunAsync returns the final report.
            string result = await agent.RunAsync(paymentId, policy);
            Console.WriteLine($"Result: {result}");
            return 0;
        }
        catch (Exception error) when (
            error is HttpRequestException or TaskCanceledException or JsonException or
            InvalidOperationException or KeyNotFoundException)
        {
            Console.Error.WriteLine($"Investigation stopped. {error.Message}");
            return 1;
        }
    }
}
