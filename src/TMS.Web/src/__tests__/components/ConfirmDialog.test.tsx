import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { ConfirmDialog } from "../../components/ConfirmDialog";

describe("ConfirmDialog", () => {
  it("renders title, description, inline role=alert error, and calls confirm/cancel", () => {
    const onConfirm = vi.fn();
    const onCancel = vi.fn();

    render(
      <ConfirmDialog
        open={true}
        title="Delete task"
        description="Move task to Trash?"
        confirmLabel="Delete"
        errorMessage="Completed tasks cannot be deleted."
        onConfirm={onConfirm}
        onCancel={onCancel}
      />
    );

    expect(screen.getByRole("heading", { name: "Delete task" })).toBeInTheDocument();
    expect(screen.getByText("Move task to Trash?")).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("Completed tasks cannot be deleted.");

    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    expect(onConfirm).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  it("disables buttons while pending", () => {
    render(
      <ConfirmDialog
        open={true}
        title="Deactivate user"
        description="Proceed?"
        confirmLabel="Deactivate"
        isPending={true}
        onConfirm={vi.fn()}
        onCancel={vi.fn()}
      />
    );

    expect(screen.getByRole("button", { name: "Cancel" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Working..." })).toBeDisabled();
  });

  it("calls onCancel on Escape when idle and blocks dismiss while pending", () => {
    const onCancel = vi.fn();
    const { rerender } = render(
      <ConfirmDialog
        open={true}
        title="Delete task"
        description="Proceed?"
        confirmLabel="Delete"
        onConfirm={vi.fn()}
        onCancel={onCancel}
      />
    );

    fireEvent.keyDown(screen.getByRole("dialog"), { key: "Escape" });
    expect(onCancel).toHaveBeenCalledTimes(1);

    onCancel.mockClear();
    rerender(
      <ConfirmDialog
        open={true}
        title="Delete task"
        description="Proceed?"
        confirmLabel="Delete"
        isPending={true}
        onConfirm={vi.fn()}
        onCancel={onCancel}
      />
    );

    fireEvent.keyDown(screen.getByRole("dialog"), { key: "Escape" });
    expect(onCancel).not.toHaveBeenCalled();
  });
});
