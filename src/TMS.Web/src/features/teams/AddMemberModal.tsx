import { useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { TeamDto, TeamMemberDto, TeamRole } from "../../types/api";
import { useUpsertTeamMember } from "./useTeams";
import { useUsers } from "./useUsers";

const ROLE_OPTIONS = [
  { value: "Member", label: "Member" },
  { value: "TeamLead", label: "Team Lead" }
];

export interface AddMemberModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  team: TeamDto;
  existingMembers: TeamMemberDto[];
}

export function AddMemberModal({ open, onOpenChange, team, existingMembers }: AddMemberModalProps) {
  const upsertMember = useUpsertTeamMember(team.id);
  const {
    data: users,
    isPending: usersLoading,
    isError: usersError,
    refetch: refetchUsers
  } = useUsers(team.adminId, open);
  const [selectedUserId, setSelectedUserId] = useState("");
  const [selectedRole, setSelectedRole] = useState<TeamRole>("Member");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const existingIds = new Set(existingMembers.map((member) => member.userId));
  const candidateOptions = (users ?? [])
    .filter(
      (user) =>
        user.isActive &&
        user.role === "Standard" &&
        user.adminId === team.adminId &&
        !existingIds.has(user.id)
    )
    .map((user) => ({ value: user.id, label: user.email }));

  function handleClose() {
    setSelectedUserId("");
    setSelectedRole("Member");
    setErrorMessage(null);
    onOpenChange(false);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (upsertMember.isPending) {
      return;
    }

    setErrorMessage(null);

    if (!selectedUserId) {
      setErrorMessage("Please select a user.");
      return;
    }

    try {
      await upsertMember.mutateAsync({
        userId: selectedUserId,
        payload: { role: selectedRole }
      });
      handleClose();
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not add member to team.");
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !upsertMember.isPending) {
          handleClose();
        }
      }}
      title={`Add member to ${team.name}`}
      description="Only active Standard users in this team's Admin scope can be added."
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

        {usersLoading && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading available users...</p>
        )}

        {usersError && (
          <div
            role="alert"
            className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            <span>Could not load available users.</span>
            <Button variant="outline" size="sm" onClick={() => void refetchUsers()}>
              Retry
            </Button>
          </div>
        )}

        {!usersLoading && !usersError && candidateOptions.length === 0 && (
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
            No eligible active users available to add.
          </p>
        )}

        {!usersLoading && !usersError && candidateOptions.length > 0 && (
          <>
            <div className="flex flex-col gap-1.5">
              <label htmlFor="add-member-user" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                User
              </label>
              <Select
                id="add-member-user"
                ariaLabel="User"
                value={selectedUserId}
                onValueChange={setSelectedUserId}
                options={candidateOptions}
                placeholder="Select user"
                disabled={upsertMember.isPending}
              />
            </div>

            <div className="flex flex-col gap-1.5">
              <label htmlFor="add-member-role" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Team role
              </label>
              <Select
                id="add-member-role"
                ariaLabel="Team role"
                value={selectedRole}
                onValueChange={(value) => setSelectedRole(value as TeamRole)}
                options={ROLE_OPTIONS}
                disabled={upsertMember.isPending}
              />
            </div>
          </>
        )}

        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" onClick={handleClose} disabled={upsertMember.isPending}>
            Cancel
          </Button>
          {!usersError && candidateOptions.length > 0 && (
            <Button type="submit" disabled={upsertMember.isPending}>
              {upsertMember.isPending ? "Adding..." : "Add member"}
            </Button>
          )}
        </div>
      </form>
    </Dialog>
  );
}
