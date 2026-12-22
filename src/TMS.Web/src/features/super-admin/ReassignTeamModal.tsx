import { useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { AdminDto } from "../../types/api";
import { useTeams } from "../teams/useTeams";
import { useReassignTeam } from "./useAdmins";

export interface ReassignTeamModalProps {
  sourceAdmin: AdminDto | null;
  admins: AdminDto[];
  onClose: () => void;
}

export function ReassignTeamModal({ sourceAdmin, admins, onClose }: ReassignTeamModalProps) {
  const reassignTeam = useReassignTeam();
  const {
    data: teams,
    isPending: teamsLoading,
    isError: teamsError,
    refetch: refetchTeams
  } = useTeams(sourceAdmin?.id, sourceAdmin !== null);
  const [selectedTeamId, setSelectedTeamId] = useState("");
  const [targetAdminId, setTargetAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [successMessage, setSuccessMessage] = useState<string | null>(null);

  const targetOptions = admins
    .filter((admin) => admin.isActive && admin.id !== sourceAdmin?.id)
    .map((admin) => ({ value: admin.id, label: admin.email }));

  const teamOptions = (teams ?? []).map((team) => ({
    value: team.id,
    label: team.name
  }));

  function handleClose() {
    setSelectedTeamId("");
    setTargetAdminId("");
    setErrorMessage(null);
    setSuccessMessage(null);
    onClose();
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (reassignTeam.isPending) {
      return;
    }

    setErrorMessage(null);
    setSuccessMessage(null);

    if (!selectedTeamId) {
      setErrorMessage("Please select a team to reassign.");
      return;
    }

    if (!targetAdminId) {
      setErrorMessage("Please select a target Admin.");
      return;
    }

    try {
      const result = await reassignTeam.mutateAsync({
        teamId: selectedTeamId,
        payload: { targetAdminId }
      });
      setSuccessMessage(`Team reassigned (${result.tasksReassigned} task(s) moved).`);
      setSelectedTeamId("");
      setTargetAdminId("");
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not reassign team.");
    }
  }

  return (
    <Dialog
      open={sourceAdmin !== null}
      onOpenChange={(open) => {
        if (!open && !reassignTeam.isPending) {
          handleClose();
        }
      }}
      title="Reassign team"
      description={
        sourceAdmin
          ? `Move a team out of ${sourceAdmin.email}'s scope. Memberships and open task assignees will be cleared.`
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

        {successMessage && (
          <div
            role="status"
            className="rounded-lg bg-[var(--status-done-container)] px-3 py-2 text-sm text-[var(--status-on-done)]"
          >
            {successMessage}
          </div>
        )}

        {teamsLoading && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading teams...</p>
        )}

        {teamsError && (
          <div
            role="alert"
            className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            <span>Could not load teams for this Admin.</span>
            <Button variant="outline" size="sm" onClick={() => void refetchTeams()}>
              Retry
            </Button>
          </div>
        )}

        {!teamsLoading && !teamsError && teamOptions.length === 0 && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
            This Admin has no teams to reassign.
          </p>
        )}

        {!teamsLoading && !teamsError && teamOptions.length > 0 && (
          <>
            <div className="flex flex-col gap-1.5">
              <label htmlFor="reassign-team-select" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Team
              </label>
              <Select
                id="reassign-team-select"
                ariaLabel="Team"
                value={selectedTeamId}
                onValueChange={setSelectedTeamId}
                options={teamOptions}
                placeholder="Select team"
                disabled={reassignTeam.isPending}
              />
            </div>

            <div className="flex flex-col gap-1.5">
              <label htmlFor="reassign-admin-select" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Target Admin
              </label>
              <Select
                id="reassign-admin-select"
                ariaLabel="Target Admin"
                value={targetAdminId}
                onValueChange={setTargetAdminId}
                options={targetOptions}
                placeholder="Select active Admin"
                disabled={reassignTeam.isPending || targetOptions.length === 0}
              />
              {targetOptions.length === 0 && (
                <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                  No other active Admins available.
                </p>
              )}
            </div>
          </>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={reassignTeam.isPending}>
            Close
          </Button>
          {teamOptions.length > 0 && (
            <Button type="submit" disabled={reassignTeam.isPending || targetOptions.length === 0}>
              {reassignTeam.isPending ? "Reassigning..." : "Reassign team"}
            </Button>
          )}
        </div>
      </form>
    </Dialog>
  );
}
