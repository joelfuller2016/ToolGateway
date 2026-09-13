namespace ToolGateway.Plugins.SelfImprover.Models;

/// <summary>
/// Request to run the self-refine loop: generate, critique, and improve iteratively.
/// </summary>
public sealed record RefineRequest(string Input, string? Criteria, string? Model, int? MaxIterations);

/// <summary>
/// Request to generate a self-reflection on a failure or unexpected outcome.
/// </summary>
public sealed record ReflectRequest(string? AppName, string? TaskType, string Error, string? Context);

/// <summary>
/// Request to score an output against criteria on a 0-100 scale.
/// </summary>
public sealed record EvaluateRequest(string Output, string Criteria, string? Model);

/// <summary>
/// Request to store a lesson learned from a task execution.
/// </summary>
public sealed record LearnRequest(string? AppName, string? TaskType, string Input, string Output, bool Success, string? Reflection);

/// <summary>
/// Request to recall relevant context (reflections, skills, prompts) for a task.
/// </summary>
public sealed record RecallRequest(string? AppName, string? TaskType, string? Context);

/// <summary>
/// Request to research a topic using AI and optional external sources.
/// </summary>
public sealed record ResearchRequest(string Query, List<string>? Sources, string Mode = "model_summary");

/// <summary>
/// Request for direct chat completion via ZeroRouter.
/// </summary>
public sealed record ChatRequest(List<ChatMessage> Messages, string? Model, bool Stream);

/// <summary>
/// A single message in a chat conversation.
/// </summary>
public sealed record ChatMessage(string Role, string Content);

/// <summary>
/// Request to create a reusable skill with a prompt template.
/// </summary>
public sealed record CreateSkillRequest(
    string? AppName,
    string? TaskType,
    string SkillName,
    string? Description,
    string PromptTemplate,
    string? ExampleInput,
    string? ExampleOutput);

/// <summary>
/// Request to evolve a prompt using OPRO-style optimization with test cases.
/// </summary>
public sealed record EvolvePromptRequest(
    string? AppName,
    string? TaskType,
    string CurrentPrompt,
    List<TestCase> TestCases,
    string? Metric);

/// <summary>
/// A single test case for prompt evolution evaluation.
/// </summary>
public sealed record TestCase(string Input, string? ExpectedOutput);

/// <summary>
/// Request to create an improvement plan.
/// </summary>
public sealed record CreatePlanRequest(
    string Title,
    string? Description,
    string? Category,
    string? Priority,
    List<string>? SuggestedActions);

/// <summary>
/// Request to update an existing improvement plan's status, priority, or description.
/// </summary>
public sealed record UpdatePlanRequest(string? Status, string? Priority, string? Description);

/// <summary>
/// Request to store a memory entry with category and confidence.
/// </summary>
public sealed record CreateMemoryRequest(string Category, string Key, string Value, double? Confidence, string? Source);

/// <summary>
/// Request to run an autonomous self-improvement cycle.
/// The system analyzes its own logs, generates plans, and loops until satisfied.
/// </summary>
public sealed record AutoImproveRequest(int? MaxCycles, string? FocusArea);
