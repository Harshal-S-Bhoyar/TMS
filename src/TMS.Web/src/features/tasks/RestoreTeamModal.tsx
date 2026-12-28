import { useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { DeletedTeamDto } from "../../types/api";
import { useAdmins } from "../super-admin/useAdmins";
import { useRestoreTeam } from "../teams/useTeams";

export interface RestoreTeamModalProps {
  team: DeletedTeamDto | null;
  onClose: () => void;
  onRestored?: (teamName: string, targetEmail: string) => void;
}

export function RestoreTeamModal({ team, onClose, onRestored }: RestoreTeamModalProps) {
  const open = team !== null;
  const adminsQuery = useAdmins(open);
  const restoreTeam = useRestoreTeam();
  const [targetAdminId, setTargetAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const activeTeamIdRef = useRef<string | null>(team?.id ?? null);
  activeTeamIdRef.current = team?.id ?? null;

  useEffect(() => {
    setTargetAdminId("");
    setErrorMessage(null);
  }, [team?.id]);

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
    if (!team || restoreTeam.isPending) {
      return;
    }

    setErrorMessage(null);

    if (!targetAdminId || !isValidTarget) {
      setErrorMessage("Please select an active target Admin.");
      return;
    }

    const submittedTeamId = team.id;
    try {
      const restored = await restoreTeam.mutateAsync({
        teamId: submittedTeamId,
        payload: { targetAdminId }
      });
      if (activeTeamIdRef.current !== submittedTeamId) {
        return;
      }
      setTargetAdminId("");
      setErrorMessage(null);
      if (onRestored) {
        onRestored(restored.name, restored.adminEmail);
      }
      onClose();
    } catch (error) {
      if (activeTeamIdRef.current !== submittedTeamId) {
        return;
      }
      const apiError = error as ApiError;
      const fallback = error instanceof Error ? error.message : "Could not restore team.";
      setErrorMessage(apiError.detail ?? apiError.title ?? fallback);
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !restoreTeam.isPending) {
          handleClose();
        }
      }}
      title="Restore team to active Admin"
      description={
        team
          ? `Owner Admin (${team.adminEmail}) is inactive. Select an active Admin to restore "${team.name}" and move its tasks.`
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
            <label htmlFor="restore-team-admin-select" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Target Admin
            </label>
            <Select
              id="restore-team-admin-select"
              ariaLabel="Target Admin"
              value={targetAdminId}
              onValueChange={setTargetAdminId}
              options={targetOptions}
              placeholder="Select active Admin"
              disabled={restoreTeam.isPending || targetOptions.length === 0}
            />
            {targetOptions.length === 0 && (
              <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                No active Admins available.
              </p>
            )}
          </div>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={restoreTeam.isPending}>
            Cancel
          </Button>
          <Button type="submit" disabled={restoreTeam.isPending || targetOptions.length === 0 || (targetAdminId !== "" && !isValidTarget)}>
            {restoreTeam.isPending ? "Restoring..." : "Restore team"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
