import { describe, expect, it } from "vitest";
import { generateTempPassword } from "../../lib/generatePassword";

describe("generateTempPassword", () => {
  it("generates a 16-character alphanumeric password with upper, lower, and digit", () => {
    for (let i = 0; i < 20; i++) {
      const password = generateTempPassword();
      expect(password).toHaveLength(16);
      expect(/^[A-Za-z0-9]+$/.test(password)).toBe(true);
      expect(/[A-Z]/.test(password)).toBe(true);
      expect(/[a-z]/.test(password)).toBe(true);
      expect(/[0-9]/.test(password)).toBe(true);
    }
  });

  it("produces distinct values across repeated calls", () => {
    const samples = new Set<string>();
    for (let i = 0; i < 10; i++) {
      samples.add(generateTempPassword());
    }
    expect(samples.size).toBe(10);
  });
});
