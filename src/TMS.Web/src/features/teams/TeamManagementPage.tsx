import { useEffect, useRef, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { ConfirmDialog } from "../../components/ConfirmDialog";
import { ResetPasswordModal, type ResetPasswordTarget } from "../../components/ResetPasswordModal";
import { Button } from "../../components/ui/button";
import { parseAdminIdParam } from "../../lib/adminFilter";
import type { ManagedUserDto, TeamDto } from "../../types/api";
import { useCurrentUser } from "../auth/useCurrentUser";
import { useAdmins } from "../super-admin/useAdmins";
import { CreateTeamModal } from "./CreateTeamModal";
import { CreateUserModal } from "./CreateUserModal";
import { MembersPanel } from "./MembersPanel";
import { ReactivateUserModal } from "./ReactivateUserModal";
import { ReassignUserModal } from "./ReassignUserModal";
import { TeamsPanel } from "./TeamsPanel";
import { useDeleteTeam, useTeams } from "./useTeams";
import { useDeactivateUser, useReactivateUser, useUsers } from "./useUsers";
import { UsersDirectoryPanel } from "./UsersDirectoryPanel";

type ActiveTab = "teams" | "users";

const MANAGEMENT_TABS: { id: ActiveTab; label: string }[] = [
  { id: "teams", label: "Teams & Members" },
  { id: "users", label: "Users" }
];

export function TeamManagementPage() {
  const { data: currentUser } = useCurrentUser();
  const isSuperAdmin = currentUser?.role === "SuperAdmin";
  const [searchParams] = useSearchParams();

  const [activeTab, setActiveTab] = useState<ActiveTab>("teams");
  const [selectedTeamId, setSelectedTeamId] = useState<string | null>(null);
  const [isCreateTeamOpen, setIsCreateTeamOpen] = useState(false);
  const [isCreateUserOpen, setIsCreateUserOpen] = useState(false);
  const [resetTarget, setResetTarget] = useState<ResetPasswordTarget | null>(null);
  const [deactivateTarget, setDeactivateTarget] = useState<ManagedUserDto | null>(null);
  const [deactivateError, setDeactivateError] = useState<string | null>(null);
  const [reactivateTarget, setReactivateTarget] = useState<ManagedUserDto | null>(null);
  const [reactivateError, setReactivateError] = useState<string | null>(null);
  const [reactivateModalUser, setReactivateModalUser] = useState<ManagedUserDto | null>(null);
  const [reassignTarget, setReassignTarget] = useState<ManagedUserDto | null>(null);
  const [reassignNotice, setReassignNotice] = useState<string | null>(null);
  const [deleteTeamTarget, setDeleteTeamTarget] = useState<TeamDto | null>(null);
  const [deleteTeamError, setDeleteTeamError] = useState<string | null>(null);
  const deactivateUser = useDeactivateUser();
  const reactivateUser = useReactivateUser();
  const deleteTeam = useDeleteTeam();

  const selectedAdminId = isSuperAdmin ? parseAdminIdParam(searchParams) : undefined;
  const selectedAdminIdRef = useRef<string | undefined>(selectedAdminId);
  selectedAdminIdRef.current = selectedAdminId;
  const deleteTeamTargetIdRef = useRef<string | null>(deleteTeamTarget?.id ?? null);
  deleteTeamTargetIdRef.current = deleteTeamTarget?.id ?? null;
  const reactivateTargetIdRef = useRef<string | null>(reactivateTarget?.id ?? null);
  reactivateTargetIdRef.current = reactivateTarget?.id ?? null;

  const adminsQuery = useAdmins(isSuperAdmin);
  const teamsQuery = useTeams(selectedAdminId);
  const usersQuery = useUsers(selectedAdminId);

  useEffect(() => {
    setSelectedTeamId(null);
    setResetTarget(null);
    setDeactivateTarget(null);
    setDeactivateError(null);
    setReactivateTarget(null);
    setReactivateError(null);
    setReactivateModalUser(null);
    setReassignTarget(null);
    setReassignNotice(null);
    setDeleteTeamTarget(null);
    setDeleteTeamError(null);
  }, [selectedAdminId]);

  const admins = isSuperAdmin ? adminsQuery.data ?? [] : [];
  const teams = teamsQuery.data ?? [];
  const users = usersQuery.data ?? [];

  const activeTeam =
    teams.find((team) => team.id === selectedTeamId) ?? (teams.length > 0 ? teams[0] : null);

  return (
    <section className="flex flex-col gap-6">
      <div>
        <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
          Teams &amp; users
        </h1>
        <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
          Manage team rosters, Team Lead assignments, and Standard user accounts.
        </p>
      </div>

      {isSuperAdmin && adminsQuery.isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load Admin scopes for filtering and creation.</span>
          <Button variant="outline" size="sm" onClick={() => void adminsQuery.refetch()}>
            Retry
          </Button>
        </div>
      )}

      <div role="tablist" aria-label="Management views" className="flex items-center gap-2 border-b border-[var(--md-sys-color-outline-variant)]">
        {MANAGEMENT_TABS.map((tab) => (
          <button
            key={tab.id}
            type="button"
            role="tab"
            aria-selected={activeTab === tab.id}
            onClick={() => setActiveTab(tab.id)}
            className={[
              "border-b-2 px-4 py-2 text-sm font-medium cursor-pointer",
              activeTab === tab.id
                ? "border-[var(--md-sys-color-primary)] text-[var(--md-sys-color-primary)]"
                : "border-transparent text-[var(--md-sys-color-on-surface-variant)] hover:text-[var(--md-sys-color-on-surface)]"
            ].join(" ")}
          >
            {tab.label}
          </button>
        ))}
      </div>

      {reassignNotice && (
        <div
          role="status"
          className="flex items-center justify-between gap-2 rounded-lg bg-[var(--status-done-container)] px-4 py-3 text-sm text-[var(--status-on-done)]"
        >
          <span>{reassignNotice}</span>
          <Button variant="ghost" size="sm" onClick={() => setReassignNotice(null)}>
            Dismiss
          </Button>
        </div>
      )}

      {activeTab === "teams" ? (
        <div className="grid gap-6 lg:grid-cols-[320px_1fr]">
          <TeamsPanel
            teams={teams}
            isPending={teamsQuery.isPending}
            isError={teamsQuery.isError}
            selectedTeamId={activeTeam?.id ?? null}
            selectedAdminId={selectedAdminId}
            onSelectTeam={setSelectedTeamId}
            onRetry={() => void teamsQuery.refetch()}
            onCreateClick={() => setIsCreateTeamOpen(true)}
            onDeleteTeam={
              isSuperAdmin
                ? (team) => {
                    setDeleteTeamError(null);
                    setDeleteTeamTarget(team);
                  }
                : undefined
            }
          />
          <MembersPanel team={activeTeam} />
        </div>
      ) : (
        <UsersDirectoryPanel
          users={users}
          isPending={usersQuery.isPending}
          isError={usersQuery.isError}
          showAdminColumn={isSuperAdmin}
          onRetry={() => void usersQuery.refetch()}
          onCreateClick={() => setIsCreateUserOpen(true)}
          onResetPassword={(user) => setResetTarget({ id: user.id, email: user.email })}
          onReassign={
            isSuperAdmin
              ? (user) => {
                  setReassignNotice(null);
                  setReassignTarget(user);
                }
              : undefined
          }
          onDeactivate={(user) => {
            setDeactivateError(null);
            setDeactivateTarget(user);
          }}
          canReactivateOrphan={isSuperAdmin}
          onReactivate={(user) => {
            if (user.adminIsActive) {
              setReactivateError(null);
              setReactivateTarget(user);
            } else if (isSuperAdmin) {
              setReactivateModalUser(user);
            }
          }}
        />
      )}

      <CreateTeamModal
        open={isCreateTeamOpen}
        onOpenChange={setIsCreateTeamOpen}
        isSuperAdmin={isSuperAdmin}
        admins={admins}
        defaultAdminId={selectedAdminId}
        onCreated={(team) => setSelectedTeamId(team.id)}
      />
      <CreateUserModal
        open={isCreateUserOpen}
        onOpenChange={setIsCreateUserOpen}
        isSuperAdmin={isSuperAdmin}
        admins={admins}
        defaultAdminId={selectedAdminId}
      />
      <ResetPasswordModal target={resetTarget} onClose={() => setResetTarget(null)} />
      <ReassignUserModal
        user={reassignTarget}
        admins={isSuperAdmin ? adminsQuery.data : undefined}
        onClose={() => setReassignTarget(null)}
        onSuccess={(message) => setReassignNotice(message)}
      />
      <ReactivateUserModal
        user={reactivateModalUser}
        onClose={() => setReactivateModalUser(null)}
      />
      <ConfirmDialog
        open={deleteTeamTarget !== null}
        title="Delete team"
        description={
          deleteTeamTarget
            ? `Move team "${deleteTeamTarget.name}" to Trash? Members must be removed and all open tasks closed or deleted first.`
            : ""
        }
        confirmLabel="Delete team"
        isPending={deleteTeam.isPending}
        errorMessage={deleteTeamError}
        onCancel={() => {
          setDeleteTeamError(null);
          setDeleteTeamTarget(null);
        }}
        onConfirm={() => {
          if (!deleteTeamTarget) {
            return;
          }
          const targetId = deleteTeamTarget.id;
          const requestAdminId = selectedAdminId;
          setDeleteTeamError(null);
          deleteTeam.mutate(targetId, {
            onSuccess: () => {
              if (selectedAdminIdRef.current !== requestAdminId) {
                return;
              }
              if (selectedTeamId === targetId) {
                setSelectedTeamId(null);
              }
              if (deleteTeamTargetIdRef.current === targetId) {
                setDeleteTeamTarget(null);
              }
            },
            onError: (error) => {
              if (selectedAdminIdRef.current !== requestAdminId || deleteTeamTargetIdRef.current !== targetId) {
                return;
              }
              setDeleteTeamError(error.detail ?? error.title ?? "Could not delete team.");
            }
          });
        }}
      />
      <ConfirmDialog
        open={deactivateTarget !== null}
        title="Deactivate user"
        description={
          deactivateTarget
            ? `Deactivate "${deactivateTarget.email}"? This immediately signs them out, removes team memberships, and unassigns open tasks.`
            : ""
        }
        confirmLabel="Deactivate"
        isPending={deactivateUser.isPending}
        errorMessage={deactivateError}
        onCancel={() => {
          setDeactivateError(null);
          setDeactivateTarget(null);
        }}
        onConfirm={() => {
          if (!deactivateTarget) {
            return;
          }
          const requestAdminId = selectedAdminId;
          setDeactivateError(null);
          deactivateUser.mutate(deactivateTarget.id, {
            onSuccess: () => {
              if (selectedAdminIdRef.current !== requestAdminId) {
                return;
              }
              setDeactivateTarget(null);
            },
            onError: (error) => {
              if (selectedAdminIdRef.current !== requestAdminId) {
                return;
              }
              setDeactivateError(error.detail ?? error.title ?? "Could not deactivate user.");
            }
          });
        }}
      />
      <ConfirmDialog
        open={reactivateTarget !== null}
        title="Reactivate user"
        description={
          reactivateTarget
            ? `Reactivate "${reactivateTarget.email}"? They will be able to sign in again with their previous password and remain unassigned to any team.`
            : ""
        }
        confirmLabel="Reactivate"
        confirmVariant="primary"
        isPending={reactivateUser.isPending}
        errorMessage={reactivateError}
        onCancel={() => {
          setReactivateError(null);
          setReactivateTarget(null);
        }}
        onConfirm={() => {
          if (!reactivateTarget) {
            return;
          }
          const targetId = reactivateTarget.id;
          const requestAdminId = selectedAdminId;
          setReactivateError(null);
          reactivateUser.mutate(
            { userId: targetId },
            {
              onSuccess: () => {
                if (selectedAdminIdRef.current !== requestAdminId) {
                  return;
                }
                if (reactivateTargetIdRef.current === targetId) {
                  setReactivateTarget(null);
                }
              },
              onError: (error) => {
                if (selectedAdminIdRef.current !== requestAdminId || reactivateTargetIdRef.current !== targetId) {
                  return;
                }
                setReactivateError(error.detail ?? error.title ?? "Could not reactivate user.");
              }
            }
          );
        }}
      />
    </section>
  );
}
