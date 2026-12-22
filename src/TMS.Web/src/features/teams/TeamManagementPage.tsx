import { useState } from "react";
import { ResetPasswordModal, type ResetPasswordTarget } from "../../components/ResetPasswordModal";
import { Button } from "../../components/ui/button";
import { Select } from "../../components/ui/select";
import { useCurrentUser } from "../auth/useCurrentUser";
import { useAdmins } from "../super-admin/useAdmins";
import { CreateTeamModal } from "./CreateTeamModal";
import { CreateUserModal } from "./CreateUserModal";
import { MembersPanel } from "./MembersPanel";
import { TeamsPanel } from "./TeamsPanel";
import { useTeams } from "./useTeams";
import { useUsers } from "./useUsers";
import { UsersDirectoryPanel } from "./UsersDirectoryPanel";

type ActiveTab = "teams" | "users";

const MANAGEMENT_TABS: { id: ActiveTab; label: string }[] = [
  { id: "teams", label: "Teams & Members" },
  { id: "users", label: "Users" }
];

export function TeamManagementPage() {
  const { data: currentUser } = useCurrentUser();
  const isSuperAdmin = currentUser?.role === "SuperAdmin";

  const [activeTab, setActiveTab] = useState<ActiveTab>("teams");
  const [adminFilter, setAdminFilter] = useState("all");
  const [selectedTeamId, setSelectedTeamId] = useState<string | null>(null);
  const [isCreateTeamOpen, setIsCreateTeamOpen] = useState(false);
  const [isCreateUserOpen, setIsCreateUserOpen] = useState(false);
  const [resetTarget, setResetTarget] = useState<ResetPasswordTarget | null>(null);

  const selectedAdminId = isSuperAdmin && adminFilter !== "all" ? adminFilter : undefined;
  const adminsQuery = useAdmins(isSuperAdmin);
  const teamsQuery = useTeams(selectedAdminId);
  const usersQuery = useUsers(selectedAdminId);

  const admins = isSuperAdmin ? adminsQuery.data ?? [] : [];
  const teams = teamsQuery.data ?? [];
  const users = usersQuery.data ?? [];

  const activeTeam =
    teams.find((team) => team.id === selectedTeamId) ?? (teams.length > 0 ? teams[0] : null);

  const adminFilterOptions = [
    { value: "all", label: "All Admins" },
    ...admins.map((admin) => ({
      value: admin.id,
      label: admin.isActive ? admin.email : `${admin.email} (Inactive)`
    }))
  ];

  return (
    <section className="flex flex-col gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
            Teams &amp; users
          </h1>
          <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            Manage team rosters, Team Lead assignments, and Standard user accounts.
          </p>
        </div>

        {isSuperAdmin && (
          <div className="w-64">
            <label
              htmlFor="admin-scope-filter"
              className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]"
            >
              Filter by Admin
            </label>
            <Select
              id="admin-scope-filter"
              ariaLabel="Filter by Admin"
              value={adminFilter}
              onValueChange={(value) => {
                setAdminFilter(value);
                setSelectedTeamId(null);
              }}
              options={adminFilterOptions}
            />
          </div>
        )}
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

      {activeTab === "teams" ? (
        <div className="grid gap-6 lg:grid-cols-[320px_1fr]">
          <TeamsPanel
            teams={teams}
            isPending={teamsQuery.isPending}
            isError={teamsQuery.isError}
            selectedTeamId={activeTeam?.id ?? null}
            onSelectTeam={setSelectedTeamId}
            onRetry={() => void teamsQuery.refetch()}
            onCreateClick={() => setIsCreateTeamOpen(true)}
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
    </section>
  );
}
