import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import { layoutStore } from "../features/shell/layoutStore";
import { settingsStore } from "../features/settings/settingsStore";
import { ModelSetupPrompt } from "../features/shell/ModelSetupPrompt";

vi.mock("../protocol/ipc", () => ({
  ipcClient: {
    invoke: vi.fn(),
  },
}));

const unconfigured = {
  modelName: "",
  modelEndpoint: "",
  secrets: { model: { hasStored: false } },
};

const configured = {
  modelName: "gpt-4.1-mini",
  modelEndpoint: "https://api.openai.com/v1",
  secrets: { model: { hasStored: true } },
};

describe("ModelSetupPrompt", () => {
  beforeEach(() => {
    settingsStore.resetForTests();
    layoutStore.resetForTests();
    vi.mocked(ipcClient.invoke).mockReset();
  });

  it("shows a prompt when the model is missing and opens settings", async () => {
    vi.mocked(ipcClient.invoke).mockImplementation(async (method: string) => {
      if (method === "settings.getState") return unconfigured;
      return { ok: true };
    });

    render(<ModelSetupPrompt />);

    expect(await screen.findByText("尚未配置模型")).toBeTruthy();
    expect(screen.getByText("请填写 API Key、模型名和模型地址，才能开始对话。")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "去配置" }));
    expect(layoutStore.getSnapshot().page).toBe("Settings");
    expect(ipcClient.invoke).toHaveBeenCalledWith("sidebar.navigate", { target: "Settings" });
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("dismisses the prompt without opening settings", async () => {
    vi.mocked(ipcClient.invoke).mockResolvedValue(unconfigured);
    render(<ModelSetupPrompt />);
    expect(await screen.findByRole("status")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "关闭" }));
    expect(screen.queryByRole("status")).toBeNull();
    expect(layoutStore.getSnapshot().page).toBe("Chat");
  });

  it("stays hidden when the endpoint, model name, and API key are set", async () => {
    vi.mocked(ipcClient.invoke).mockResolvedValue(configured);
    render(<ModelSetupPrompt />);
    await waitFor(() => {
      expect(settingsStore.getSnapshot().modelName).toBe("gpt-4.1-mini");
    });
    expect(screen.queryByRole("status")).toBeNull();
  });
});
