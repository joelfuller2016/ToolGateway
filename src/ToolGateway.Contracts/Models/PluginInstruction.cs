namespace ToolGateway.Contracts.Models;

/// <summary>
/// A single documentation instruction provided by a plugin, rendered as Markdown content.
/// </summary>
/// <param name="Title">Short title summarizing the instruction.</param>
/// <param name="Content">Full instruction content in Markdown format.</param>
/// <param name="Category">Classification of the instruction's purpose.</param>
/// <param name="Order">Sort order within the category; lower values appear first.</param>
public sealed record PluginInstruction(
    string Title,
    string Content,
    InstructionCategory Category,
    int Order);
