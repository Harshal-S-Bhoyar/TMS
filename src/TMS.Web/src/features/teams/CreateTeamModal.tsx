import { useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Input } from "../../components/ui/input";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { AdminDto, TeamDto } from "../../types/api";
import { useCreateTeam } from "./useTeams";

export interface CreateTeamModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  isSuperAdmin: boolean;
  admins: AdminDto[];
  defaultAdminId?: string;
  onCreated?: (team: TeamDto) => void;
}

export function CreateTeamModal({
  open,
  onOpenChange,
  isSuperAdmin,
  admins,
  defaultAdminId,
  onCreated
}: CreateTeamModalProps) {
  const createTeam = useCreateTeam();
  const [name, setName] = useState("");
  const [adminId, setAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const activeAdminOptions = admins
    .filter((admin) => admin.isActive)
    .map((admin) => ({ value: admin.id, label: admin.email }));

  function handleClose() {
    setName("");
    setAdminId("");
    setErrorMessage(null);
    onOpenChange(false);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (createTeam.isPending) {
      return;
    }

    setErrorMessage(null);

    const trimmedName = name.trim();
    if (trimmedName.length === 0) {
      setErrorMessage("Team name is required.");
      return;
    }

    const effectiveAdminId = isSuperAdmin ? adminId || defaultAdminId || "" : undefined;
    if (isSuperAdmin && !effectiveAdminId) {
      setErrorMessage("Please select an Admin owner.");
      return;
    }

    try {
      const created = await createTeam.mutateAsync({
        name: trimmedName,
        adminId: effectiveAdminId
      });
      onCreated?.(created);
      handleClose();
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not create team.");
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !createTeam.isPending) {
          handleClose();
        }
      }}
      title="Create team"
      description="Create a new team inside an Admin scope."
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

        <div className="flex flex-col gap-1.5">
          <label htmlFor="create-team-name" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Team name
          </label>
          <Input
            id="create-team-name"
            value={name}
            onChange={(event) => setName(event.target.value)}
            disabled={createTeam.isPending}
            placeholder="Platform Engineering"
          />
        </div>

        {isSuperAdmin && (
          <div className="flex flex-col gap-1.5">
            <label htmlFor="create-team-admin" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Owning Admin
            </label>
            <Select
              id="create-team-admin"
              ariaLabel="Owning Admin"
              value={adminId || defaultAdminId || ""}
              onValueChange={setAdminId}
              options={activeAdminOptions}
              placeholder="Select active Admin"
              disabled={createTeam.isPending || activeAdminOptions.length === 0}
            />
            {activeAdminOptions.length === 0 && (
              <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                No active Admins available.
              </p>
            )}
          </div>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={createTeam.isPending}>
            Cancel
          </Button>
          <Button type="submit" disabled={createTeam.isPending}>
            {createTeam.isPending ? "Creating..." : "Create team"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
