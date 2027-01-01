# Payment Investigation Demo

A small C# / .NET 10 console application accompanying **[What Exactly Is an AI Agent in .NET?](https://www.anthonygrace.com/what-exactly-is-an-ai-agent-in-net/)**

The agent investigates a synthetic payment using two read-only C# tools. The point is to see the interaction between the application, agent, model and tools. It does not contact a payment provider or modify any payment.

## 1. Getting started

Clone the repository:

```powershell
git clone https://github.com/IrishChieftain/PaymentInvestigationDemo.git
cd PaymentInvestigationDemo
```

Alternatively, download the ZIP archive from GitHub and extract it into your development folder, for example `D:\Development\Repos`.

In Visual Studio 2026, open `PaymentInvestigationDemo.slnx` using File > Open > Project/Solution.

It is equivalent to creating a new **Console App (C#)** project named `PaymentInvestigationDemo`, targeting .NET 10, and adding the three C# files. The project uses an explicit `Program.Main()`, a namespace, nullable reference types and disabled implicit usings. No additional NuGet packages are required.

| File | Purpose |
|---|---|
| `Program.cs` | Creates the agent, starts the investigation and prints the report. |
| `PaymentInvestigationAgent.cs` | Contains the instructions, tool descriptions and agent loop. The two read-only lookups share the `ReadLedger()` method. |
| `ScriptedPaymentModel.cs` | Simulates model responses so the application can run offline. It is a teaching fixture, not an LLM. |
| `PaymentInvestigationDemo.csproj` | Configures the .NET 10 console application. |

## 2. Run without an API key

Open PowerShell in the folder containing the project file.

```powershell
dotnet --list-sdks
dotnet build
dotnet run -- PAY-207 auto
```

The SDK list should include a 10.0 version. You can also start the project from Visual Studio without arguments. The default is the same synthetic payment and the same automatic tool-choice policy.

### Expected result

The offline fixture is deterministic, so the source defines the following trace.

```text
Payment: PAY-207 | Policy: auto | Model: Scripted fixture
  Step 1 | get_payment_summary(PAY-207) | {"found":true,"settled_captures":2}
  Step 2 | get_capture_details(PAY-207) | {"capture_ids":["CAP-207-A","CAP-207-B"]}
Result: Possible duplicate charge. The ledger shows 2 settled captures: CAP-207-A, CAP-207-B.
```

Try the other two sample cases.

```powershell
dotnet run -- PAY-104 auto
dotnet run -- PAY-999 auto
```

- `PAY-104` has one settled capture, so the fixture finishes after the summary lookup.
- `PAY-999` is an unknown sample payment, so the fixture reports insufficient evidence.

## 3. Follow the code in the debugger

Start in `Program.cs` at the creation of `PaymentInvestigationAgent` and step into `RunAsync()`.

Inside `PaymentInvestigationAgent.cs`, look for the comments marked MODEL, TOOLS, AGENT LOOP and TOOL EXECUTION.

1. The **agent** is our C# component, `PaymentInvestigationAgent`. It coordinates the task.
2. The **model** is the language model. In live mode, it receives instructions, the task and descriptions of the functions it can request.
3. A **tool** is a named function the model can request. The C# application executes it.
4. The **agent loop** sends the tool result back to the model so it can ask for another lookup or finish.

Set a breakpoint inside `ReadLedger()`. In the offline run for `PAY-207`, it should be reached twice. Inspect `name` and `paymentId` to see which tool is being executed and inspect the returned JSON.

The offline fixture supplies the choices with ordinary C# conditionals. To observe genuine model-directed tool selection, run the live version.

## 4. Run with a real model

You'll need an [OpenAI API key](https://platform.openai.com/api-keys) and an API account with access to a model supporting function calling through the Responses API. API billing is separate from a ChatGPT subscription.

In the same PowerShell session, enter the API key without displaying it or placing it in command history. This also works with Windows PowerShell 5.1.

```powershell
$apiKey = Read-Host -Prompt "OpenAI API key" -AsSecureString
$env:OPENAI_API_KEY = [System.Net.NetworkCredential]::new('', $apiKey).Password
Remove-Variable -Name apiKey
$env:OPENAI_MODEL = 'gpt-6-luna'
dotnet run -- --live PAY-207 auto
```

GPT-6 Luna is a model that [supports the Responses API and function calling](https://developers.openai.com/api/docs/models/gpt-6-luna). You can set a different compatible model ID if it is available in your API account.

Watch the logged tool calls. The live model can choose the order of permitted lookups or finish early. Its output will vary, and it is not guaranteed to follow the exact offline trace.

Try the three tool-choice policies.

| Policy | What the application allows |
|---|---|
| `auto` | The model chooses whether to use an available tool. |
| `require-summary` | The first lookup is required; subsequent calls use automatic choice. |
| `none` | Tool calls are disabled. |

```powershell
dotnet run -- --live PAY-207 require-summary
dotnet run -- --live PAY-207 none
```

Each live run may incur API usage charges. Clear the key from your shell when finished.

```powershell
Remove-Item Env:\OPENAI_API_KEY
```

## 5. What does workflow.AsAIAgent() mean?

In a conventional workflow, we could tell C# to get the summary and use an `if` statement to retrieve details when multiple captures are found. C# determines that sequence.

[Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/workflows/as-agents) lets us expose a compatible workflow as an `AIAgent`.

```csharp
AIAgent agent = workflow.AsAIAgent();
```

Think of this as an adapter. The caller can use the framework's agent API to run the existing workflow. The workflow keeps its predefined steps.

The console demo implements model-directed tool selection directly in C# using the Responses API. It does not install or use Microsoft Agent Framework.

## Scope

This is a teaching example built around synthetic capture IDs. It illustrates the agent loop and the difference between application-controlled and model-directed decisions. It has no write tools and does not prove an actual duplicate charge. A production application would need to validate the findings against real transaction evidence.

## License

This project is licensed under the [MIT License](LICENSE).
