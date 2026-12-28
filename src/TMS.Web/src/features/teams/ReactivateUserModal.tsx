import { useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { ManagedUserDto } from "../../types/api";
import { useAdmins } from "../super-admin/useAdmins";
import { useReactivateUser } from "./useUsers";

export interface ReactivateUserModalProps {
  user: ManagedUserDto | null;
  onClose: () => void;
}

export function ReactivateUserModal({ user, onClose }: ReactivateUserModalProps) {
  const open = user !== null;
  const adminsQuery = useAdmins(open);
  const reactivateUser = useReactivateUser();
  const [targetAdminId, setTargetAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const activeUserIdRef = useRef<string | null>(user?.id ?? null);
  activeUserIdRef.current = user?.id ?? null;

  useEffect(() => {
    setTargetAdminId("");
    setErrorMessage(null);
  }, [user?.id]);

  const activeAdmins = (adminsQuery.data ?? []).filter((admin) => admin.isActive);
  const targetOptions = activeAdmins.map((admin) => ({
    value: admin.id,
    label: admin.email
  }));
  const isValidTarget = targetOptions.some((option) => option.value === targetAdminId);

  function handleClose() {
    setTargetAdminId("");
    setErrorMessage(null);
    onClose();
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!user || reactivateUser.isPending) {
      return;
    }

    setErrorMessage(null);

    if (!targetAdminId || !isValidTarget) {
      setErrorMessage("Please select an active target Admin.");
      return;
    }

    const submittedUserId = user.id;
    try {
      await reactivateUser.mutateAsync({
        userId: submittedUserId,
        payload: { targetAdminId }
      });
      if (activeUserIdRef.current !== submittedUserId) {
        return;
      }
      setTargetAdminId("");
      setErrorMessage(null);
      onClose();
    } catch (error) {
      if (activeUserIdRef.current !== submittedUserId) {
        return;
      }
      const apiError = error as ApiError;
      const fallback = error instanceof Error ? error.message : "Could not reactivate user.";
      setErrorMessage(apiError.detail ?? apiError.title ?? fallback);
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !reactivateUser.isPending) {
          handleClose();
        }
      }}
      title="Reactivate user to active Admin"
      description={
        user
          ? `Owner Admin (${user.adminEmail}) is inactive. Select an active Admin to reactivate "${user.email}".`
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

        {adminsQuery.isPending && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading active Admins...</p>
        )}

        {adminsQuery.isError && (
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

        {!adminsQuery.isPending && !adminsQuery.isError && (
          <div className="flex flex-col gap-1.5">
            <label htmlFor="reactivate-user-admin-select" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Target Admin
            </label>
            <Select
              id="reactivate-user-admin-select"
              ariaLabel="Target Admin"
              value={targetAdminId}
              onValueChange={setTargetAdminId}
              options={targetOptions}
              placeholder="Select active Admin"
              disabled={reactivateUser.isPending || targetOptions.length === 0}
            />
            {targetOptions.length === 0 && (
              <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                No active Admins available.
              </p>
            )}
          </div>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={reactivateUser.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            disabled={
              reactivateUser.isPending ||
              adminsQuery.isPending ||
              adminsQuery.isError ||
              targetOptions.length === 0 ||
              !isValidTarget
            }
          >
            {reactivateUser.isPending ? "Reactivating..." : "Reactivate user"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
