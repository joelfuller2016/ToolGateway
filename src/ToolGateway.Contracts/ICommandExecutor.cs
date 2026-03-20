using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Defines a named, validatable command executor that processes a command and returns a typed result.
/// Implement this interface for each discrete operation a plugin exposes.
/// </summary>
/// <typeparam name="TCommand">The command input type. Must be a reference type.</typeparam>
/// <typeparam name="TResult">The result output type. Must be a reference type.</typeparam>
public interface ICommandExecutor<in TCommand, TResult>
    where TCommand : class
    where TResult : class
{
    /// <summary>
    /// Gets the unique name identifying this command within its plugin.
    /// </summary>
    string CommandName { get; }

    /// <summary>
    /// Gets a human-readable description of what this command does.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Executes the command and returns a response envelope containing the result or error.
    /// </summary>
    /// <param name="command">The command to execute.</param>
    /// <param name="ct">Cancellation token to abort execution.</param>
    /// <returns>A <see cref="CommandResponse{T}"/> wrapping the execution result.</returns>
    Task<CommandResponse<TResult>> ExecuteAsync(TCommand command, CancellationToken ct);

    /// <summary>
    /// Validates the command before execution, checking for required fields and business rules.
    /// </summary>
    /// <param name="command">The command to validate.</param>
    /// <param name="ct">Cancellation token to abort validation.</param>
    /// <returns><c>true</c> if the command is valid and can be executed; otherwise <c>false</c>.</returns>
    Task<bool> ValidateAsync(TCommand command, CancellationToken ct);
}
