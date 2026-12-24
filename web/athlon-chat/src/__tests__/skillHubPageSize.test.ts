import { describe, expect, it } from "vitest";
import { computeSkillHubPageSize } from "../features/skillhub/skillHubPageSize";

describe("computeSkillHubPageSize", () => {
  it("fits more cards on a wider and taller catalog", () => {
    const compact = computeSkillHubPageSize({
      width: 600,
      height: 360,
      cardHeight: 156,
    });
    const wide = computeSkillHubPageSize({
      width: 1200,
      height: 720,
      cardHeight: 156,
    });
    expect(compact).toBe(2 * 2);
    expect(wide).toBe(4 * 4);
    expect(wide).toBeGreaterThan(compact);
  });

  it("always keeps at least one card", () => {
    expect(computeSkillHubPageSize({ width: 80, height: 40, cardHeight: 156 })).toBe(1);
  });
});
