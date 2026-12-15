import { describe, it, expect } from "vitest";
import { resolveFileIconKind } from "../components/workspace/fileTypeIcon";

describe("resolveFileIconKind", () => {
  it("maps common extensions like VS Code / Seti", () => {
    expect(resolveFileIconKind("Program.cs")).toBe("csharp");
    expect(resolveFileIconKind("App.tsx")).toBe("react");
    expect(resolveFileIconKind("index.ts")).toBe("typescript");
    expect(resolveFileIconKind("main.js")).toBe("javascript");
    expect(resolveFileIconKind("styles.css")).toBe("css");
    expect(resolveFileIconKind("package.json")).toBe("json");
    expect(resolveFileIconKind("docker-compose.yml")).toBe("yaml");
    expect(resolveFileIconKind("Dockerfile")).toBe("docker");
    expect(resolveFileIconKind(".gitignore")).toBe("git");
  });

  it("prefers host iconKind when provided", () => {
    expect(resolveFileIconKind("weird.bin", { iconKind: "Python" })).toBe("python");
  });

  it("uses folder kind for directories", () => {
    expect(resolveFileIconKind("src", { isDirectory: true })).toBe("folder");
  });
});
