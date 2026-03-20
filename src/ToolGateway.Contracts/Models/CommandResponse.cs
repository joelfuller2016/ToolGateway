namespace ToolGateway.Contracts.Models;

/// <summary>
/// Generic envelope for command execution results, carrying either a success payload or an error message.
/// </summary>
/// <typeparam name="T">The type of the result data payload.</typeparam>
/// <param name="Success">Indicates whether the command executed successfully.</param>
/// <param name="Data">The result data when the command succeeds; <c>null</c> on failure.</param>
/// <param name="Error">Error message when the command fails; <c>null</c> on success.</param>
/// <param name="Duration">Wall-clock time elapsed during command execution.</param>
public sealed record CommandResponse<T>(
    bool Success,
    T? Data,
    string? Error,
    TimeSpan Duration)
{
    /// <summary>
    /// Creates a successful command response containing the specified data.
    /// </summary>
    /// <param name="data">The result data payload.</param>
    /// <param name="duration">Elapsed execution time.</param>
    /// <returns>A <see cref="CommandResponse{T}"/> indicating success.</returns>
    public static CommandResponse<T> Ok(T data, TimeSpan duration) =>
        new(Success: true, Data: data, Error: null, Duration: duration);

    /// <summary>
    /// Creates a failed command response containing the specified error message.
    /// </summary>
    /// <param name="error">Description of the failure.</param>
    /// <param name="duration">Elapsed execution time before or at the point of failure.</param>
    /// <returns>A <see cref="CommandResponse{T}"/> indicating failure.</returns>
    public static CommandResponse<T> Fail(string error, TimeSpan duration) =>
        new(Success: false, Data: default, Error: error, Duration: duration);
}
