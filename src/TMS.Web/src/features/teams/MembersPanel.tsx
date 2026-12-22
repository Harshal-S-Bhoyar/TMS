import { useState } from "react";
import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { Select } from "../../components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../../components/ui/table";
import type { ApiError } from "../../lib/apiClient";
import type { TeamDto, TeamMemberDto, TeamRole } from "../../types/api";
import { AddMemberModal } from "./AddMemberModal";
import { RemoveMemberDialog } from "./RemoveMemberDialog";
import { useRemoveTeamMember, useTeamMembers, useUpsertTeamMember } from "./useTeams";

// Keep TeamLead enabled even when a Lead already exists so the API's 409 conflict message is directly observable
const ROLE_OPTIONS = [
  { value: "Member", label: "Member" },
  { value: "TeamLead", label: "Team Lead" }
];

export interface MembersPanelProps {
  team: TeamDto | null;
}

export function MembersPanel({ team }: MembersPanelProps) {
  if (!team) {
    return (
      <div className="rounded-2xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
          Select a team to view and manage its members.
        </p>
      </div>
    );
  }

  return <MembersPanelContent key={team.id} team={team} />;
}

function MembersPanelContent({ team }: { team: TeamDto }) {
  const { data: members, isPending, isError, refetch } = useTeamMembers(team.id);
  const upsertMember = useUpsertTeamMember(team.id);
  const removeMember = useRemoveTeamMember(team.id);
  const [isAddOpen, setIsAddOpen] = useState(false);
  const [memberToRemove, setMemberToRemove] = useState<TeamMemberDto | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  async function handleRoleChange(member: TeamMemberDto, nextRole: TeamRole) {
    if (member.role === nextRole) {
      return;
    }

    setActionError(null);
    try {
      await upsertMember.mutateAsync({
        userId: member.userId,
        payload: { role: nextRole }
      });
    } catch (error) {
      const apiError = error as ApiError;
      setActionError(apiError.title || "Could not update member role.");
    }
  }

  async function handleConfirmRemove() {
    if (!memberToRemove) {
      return;
    }

    setActionError(null);
    try {
      await removeMember.mutateAsync(memberToRemove.userId);
      setMemberToRemove(null);
    } catch (error) {
      const apiError = error as ApiError;
      setActionError(apiError.title || "Could not remove member.");
      setMemberToRemove(null);
    }
  }

  return (
    <div className="flex flex-col gap-4 rounded-2xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 className="text-base font-medium text-[var(--md-sys-color-on-surface)]">{team.name} members</h2>
          <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">Owner: {team.adminEmail}</p>
        </div>
        <Button size="sm" onClick={() => setIsAddOpen(true)} disabled={isPending || isError}>
          Add member
        </Button>
      </div>

      {actionError && (
        <div
          role="alert"
          className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          {actionError}
        </div>
      )}

      {isPending && (
        <p className="py-4 text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading team members...</p>
      )}

      {isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load team members.</span>
          <Button variant="outline" size="sm" onClick={() => void refetch()}>
            Retry
          </Button>
        </div>
      )}

      {!isPending && !isError && members && members.length === 0 && (
        <p className="py-4 text-sm text-[var(--md-sys-color-on-surface-variant)]">
          No members in this team yet.
        </p>
      )}

      {!isPending && !isError && members && members.length > 0 && (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Email</TableHead>
              <TableHead>Status</TableHead>
              <TableHead>Role</TableHead>
              <TableHead className="text-right">Actions</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {members.map((member) => (
              <TableRow key={member.userId}>
                <TableCell className="font-medium">{member.email}</TableCell>
                <TableCell>
                  <Badge variant={member.isActive ? "success" : "neutral"}>
                    {member.isActive ? "Active" : "Inactive"}
                  </Badge>
                </TableCell>
                <TableCell className="w-40">
                  <Select
                    ariaLabel={`Role for ${member.email}`}
                    value={member.role}
                    onValueChange={(value) => void handleRoleChange(member, value as TeamRole)}
                    options={ROLE_OPTIONS}
                    disabled={upsertMember.isPending}
                  />
                </TableCell>
                <TableCell className="text-right">
                  <Button variant="outline" size="sm" onClick={() => setMemberToRemove(member)}>
                    Remove
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}

      <AddMemberModal
        open={isAddOpen}
        onOpenChange={setIsAddOpen}
        team={team}
        existingMembers={members ?? []}
      />

      <RemoveMemberDialog
        teamName={team.name}
        member={memberToRemove}
        isRemoving={removeMember.isPending}
        onCancel={() => setMemberToRemove(null)}
        onConfirm={() => void handleConfirmRemove()}
      />
    </div>
  );
}
