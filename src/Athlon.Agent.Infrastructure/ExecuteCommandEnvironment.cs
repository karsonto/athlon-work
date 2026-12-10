using System.Diagnostics;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Sso;

namespace Athlon.Agent.Infrastructure;

/// <summary>
/// Injects chat model credentials and the current SSO user into an execute_command child process
/// so skill scripts can call the API and identify the signed-in user.
/// </summary>
internal static class ExecuteCommandEnvironment
{
    internal const string AgentName = "Athlon-Agent";

    public static async Task ApplyAsync(
        ProcessStartInfo startInfo,
        ICredentialStore credentialStore,
        AppSettings settings,
        IImpSsoSessionStore? ssoSessionStore,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(credentialStore);
        ArgumentNullException.ThrowIfNull(settings);

        startInfo.Environment["ATHLON_AGENT_NAME"] = AgentName;

        await ApplyModelCredentialsAsync(startInfo, credentialStore, settings, cancellationToken)
            .ConfigureAwait(false);
        ApplySsoUser(startInfo, settings, ssoSessionStore);
    }

    private static async Task ApplyModelCredentialsAsync(
        ProcessStartInfo startInfo,
        ICredentialStore credentialStore,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var apiKey = await ModelApiKeyResolver
            .ResolveAsync(credentialStore, settings, cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            // Do not overwrite with blanks; only set when we have a real secret.
            startInfo.Environment["OPENAI_API_KEY"] = apiKey;
            startInfo.Environment["ATHLON_API_KEY"] = apiKey;
        }

        var endpoint = settings.Model.Endpoint?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            startInfo.Environment["ATHLON_ENDPOINT"] = endpoint;
            startInfo.Environment["OPENAI_BASE_URL"] = endpoint;
        }

        var model = settings.Model.ModelName?.Trim();
        if (!string.IsNullOrWhiteSpace(model))
        {
            startInfo.Environment["ATHLON_MODEL"] = model;
            startInfo.Environment["OPENAI_MODEL"] = model;
        }
    }

    private static void ApplySsoUser(
        ProcessStartInfo startInfo,
        AppSettings settings,
        IImpSsoSessionStore? ssoSessionStore)
    {
        if (!settings.Sso.Enabled || ssoSessionStore is null)
        {
            return;
        }

        var session = ssoSessionStore.GetCachedSession();
        if (session is null || ssoSessionStore.IsExpired(session))
        {
            return;
        }

        var userId = session.UserId?.Trim();
        if (!string.IsNullOrWhiteSpace(userId))
        {
            startInfo.Environment["ATHLON_USER_ID"] = userId;
        }

        var displayName = session.DisplayName?.Trim();
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            startInfo.Environment["ATHLON_USER_NAME"] = displayName;
        }
    }
}
