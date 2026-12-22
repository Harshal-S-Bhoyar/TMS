import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { CredentialsCard } from "../../components/CredentialsCard";

afterEach(() => {
  vi.restoreAllMocks();
});

describe("CredentialsCard", () => {
  it("shows confirmation when clipboard write succeeds", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", {
      value: { writeText },
      configurable: true
    });

    render(<CredentialsCard email="user@example.com" password="TempPassword123A" onDone={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: /Copy credentials/i }));

    await waitFor(() => expect(screen.getByText("Copied to clipboard.")).toBeInTheDocument());
    expect(writeText).toHaveBeenCalledWith("Email: user@example.com\nTemporary password: TempPassword123A");
  });

  it("shows fallback alert when clipboard write fails", async () => {
    const writeText = vi.fn().mockRejectedValue(new Error("Permission denied"));
    Object.defineProperty(navigator, "clipboard", {
      value: { writeText },
      configurable: true
    });

    render(<CredentialsCard email="user@example.com" password="TempPassword123A" onDone={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: /Copy credentials/i }));

    await waitFor(() =>
      expect(screen.getByText("Copy failed — select and copy manually.")).toBeInTheDocument()
    );
  });
});
