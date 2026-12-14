import type { SettingsStateSnapshot } from "../../state/settingsStore";

function text(value: unknown): string {
  return typeof value === "string" ? value.trim() : "";
}

/** Chat model is ready when the endpoint, model name, and API key are all present. */
export function isModelConfigured(state: SettingsStateSnapshot): boolean {
  const endpoint = text(state.modelEndpoint);
  const modelName = text(state.modelName);
  const hasKey = Boolean(state.secrets?.model?.hasStored || state.hasStoredApiKey);
  return endpoint.length > 0 && modelName.length > 0 && hasKey;
}
