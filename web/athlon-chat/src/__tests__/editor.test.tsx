import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent } from "@testing-library/react";
import { EditorPane } from "../features/editor/EditorPane";
import { editorStore } from "../features/editor/editorStore";
import { ipcClient } from "../protocol/ipc";

describe("EditorPane (CodeMirror 6)", () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    editorStore.resetForTests();
  });

  it("renders nothing when no tabs are open", () => {
    vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    const { container } = render(<EditorPane />);
    expect(container.querySelector("[data-testid='editor-pane']")).toBeNull();
  });

  it("renders open tabs, CodeMirror editor, save and close IPC actions", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    editorStore.applyPatch(2, {
      hasOpenTabs: true,
      activePath: "/repo/app.ts",
      tabs: [
        {
          path: "/repo/app.ts",
          displayName: "app.ts",
          tabTitle: "app.ts ●",
          pathLabel: "repo › app.ts",
          isDirty: true,
          isReadOnly: false,
          canPreview: false,
          isMarkdown: false,
          isHtml: false,
          viewMode: "code",
        },
      ],
      active: {
        path: "/repo/app.ts",
        displayName: "app.ts",
        pathLabel: "repo › app.ts",
        content: "const x = 1;",
        isDirty: true,
        isReadOnly: false,
        canPreview: false,
        isMarkdown: false,
        isHtml: false,
        viewMode: "code",
      },
    });

    render(<EditorPane />);
    expect(screen.getByTestId("codemirror-host")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    expect(invokeSpy).toHaveBeenCalledWith("editor.save", { path: "/repo/app.ts" });

    fireEvent.click(screen.getByRole("button", { name: "Close app.ts" }));
    expect(invokeSpy).toHaveBeenCalledWith("editor.closeTab", { path: "/repo/app.ts" });
  });

  it("renders Markdown preview and toggles back to code view", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    editorStore.applyPatch(3, {
      hasOpenTabs: true,
      activePath: "/repo/README.md",
      tabs: [
        {
          path: "/repo/README.md",
          displayName: "README.md",
          tabTitle: "README.md",
          pathLabel: "README.md",
          isDirty: false,
          isReadOnly: false,
          canPreview: true,
          isMarkdown: true,
          isHtml: false,
          viewMode: "preview",
        },
      ],
      active: {
        path: "/repo/README.md",
        displayName: "README.md",
        pathLabel: "README.md",
        content: "# Hello World",
        isDirty: false,
        isReadOnly: false,
        canPreview: true,
        isMarkdown: true,
        isHtml: false,
        viewMode: "preview",
      },
    });

    render(<EditorPane />);
    expect(screen.getByText("Hello World")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Code" }));
    expect(invokeSpy).toHaveBeenCalledWith("editor.setViewMode", { mode: "code" });
  });
});
