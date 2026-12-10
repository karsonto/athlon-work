using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Classifies exceptions that should surface as a recoverable shell banner instead of crashing.
/// </summary>
public static class RecoverableException
{
    public static bool IsRecoverable(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case HttpRequestException:
                case SocketException:
                case TimeoutException:
                case IOException:
                case JsonException:
                case InvalidOperationException:
                case TaskCanceledException:
                    return true;
                case OperationCanceledException:
                    // User/stop cancellation is handled by the turn host; leftover cancels from
                    // HttpClient timeouts still surface as TaskCanceledException above.
                    continue;
            }
        }

        return false;
    }

    /// <summary>
    /// Model / network failures that should offer Resume on the chat page.
    /// </summary>
    public static bool IsModelConnectivityFailure(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case HttpRequestException:
                case SocketException:
                case TimeoutException:
                case TaskCanceledException:
                    return true;
            }

            var message = current.Message;
            if (message.Contains("无法连接", StringComparison.Ordinal)
                || message.Contains("connection", StringComparison.OrdinalIgnoreCase)
                || message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                || message.Contains("actively refused", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
