import { useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { AdminDto, ManagedUserDto } from "../../types/api";
import { useAdmins, useReassignUser } from "../super-admin/useAdmins";

export interface ReassignUserModalProps {
  user: ManagedUserDto | null;
  admins?: AdminDto[];
  onClose: () => void;
  onSuccess?: (message: string) => void;
}

export function ReassignUserModal({ user, admins, onClose, onSuccess }: ReassignUserModalProps) {
  const reassignUser = useReassignUser();
  const adminsQuery = useAdmins(user !== null && admins === undefined);
  const [targetAdminId, setTargetAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const activeUserIdRef = useRef<string | null>(user?.id ?? null);
  activeUserIdRef.current = user?.id ?? null;

  useEffect(() => {
    setTargetAdminId("");
    setErrorMessage(null);
  }, [user?.id]);

  const availableAdmins = admins ?? adminsQuery.data ?? [];
  const targetOptions = availableAdmins
    .filter((admin) => admin.isActive && admin.id !== user?.adminId)
    .map((admin) => ({ value: admin.id, label: admin.email }));
  const isValidTarget = targetOptions.some((option) => option.value === targetAdminId);
  const showSelect = admins !== undefined || (!adminsQuery.isPending && !adminsQuery.isError);

  function handleClose() {
    setTargetAdminId("");
    setErrorMessage(null);
    onClose();
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!user || reassignUser.isPending) {
      return;
    }

    setErrorMessage(null);

    if (!targetAdminId || !isValidTarget) {
      setErrorMessage("Please select a target Admin.");
      return;
    }

    const submittedUserId = user.id;
    try {
      const result = await reassignUser.mutateAsync({
        userId: submittedUserId,
        payload: { targetAdminId }
      });
      if (activeUserIdRef.current !== submittedUserId) {
        return;
      }
      const message = `User reassigned (${result.tasksUnassigned} open task(s) unassigned).`;
      setTargetAdminId("");
      setErrorMessage(null);
      if (onSuccess) {
        onSuccess(message);
      }
      onClose();
    } catch (error) {
      if (activeUserIdRef.current !== submittedUserId) {
        return;
      }
      const apiError = error as ApiError;
      const fallback = error instanceof Error ? error.message : "Could not reassign user.";
      setErrorMessage(apiError.detail ?? apiError.title ?? fallback);
    }
  }

  return (
    <Dialog
      open={user !== null}
      onOpenChange={(open) => {
        if (!open && !reassignUser.isPending) {
          handleClose();
        }
      }}
      title="Reassign user"
      description={
        user
          ? `Move "${user.email}" out of ${user.adminEmail}'s scope. Team memberships will be deleted and open tasks unassigned.`
          : undefined
      }
    >
      <form onSubmit={(event) => void handleSubmit(event)} className="flex flex-col gap-4">
        {errorMessage && (
          <div
            role="alert"
            className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            {errorMessage}
          </div>
        )}

        {admins === undefined && adminsQuery.isPending && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading Admins...</p>
        )}

        {admins === undefined && adminsQuery.isError && (
          <div
            role="alert"
            className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            <span>Could not load active Admins.</span>
            <Button variant="outline" size="sm" onClick={() => void adminsQuery.refetch()}>
              Retry
            </Button>
          </div>
        )}

        {showSelect && (
          <div className="flex flex-col gap-1.5">
            <label htmlFor="reassign-user-admin-select" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Target Admin
            </label>
            <Select
              id="reassign-user-admin-select"
              ariaLabel="Target Admin"
              value={targetAdminId}
              onValueChange={setTargetAdminId}
              options={targetOptions}
              placeholder="Select active Admin"
              disabled={reassignUser.isPending || targetOptions.length === 0}
            />
            {targetOptions.length === 0 && (
              <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                No other active Admins available.
              </p>
            )}
          </div>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={reassignUser.isPending}>
            Cancel
          </Button>
          <Button type="submit" disabled={reassignUser.isPending || targetOptions.length === 0 || (targetAdminId !== "" && !isValidTarget)}>
            {reassignUser.isPending ? "Reassigning..." : "Reassign user"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
