import { useEffect, useRef, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { Button } from "../../components/ui/button";
import { Select } from "../../components/ui/select";
import { parseAdminIdParam } from "../../lib/adminFilter";
import type { DeletedTaskDto, DeletedTeamDto } from "../../types/api";
import { useCurrentUser } from "../auth/useCurrentUser";
import { useRestoreTeam, useTeams, useTeamTrash } from "../teams/useTeams";
import { DeletedTeamsTable } from "./DeletedTeamsTable";
import { RestoreTeamModal } from "./RestoreTeamModal";
import { TrashTable } from "./TrashTable";
import { useRestoreTask, useTaskTrash } from "./useTeamTasks";

type TrashTab = "tasks" | "teams";

export function TrashPage() {
  const { data: currentUser } = useCurrentUser();
  const [searchParams] = useSearchParams();
  const isSuperAdmin = currentUser?.role === "SuperAdmin";
  const isAdminOrSuperAdmin = isSuperAdmin || currentUser?.role === "Admin";
  const selectedAdminId = isSuperAdmin ? parseAdminIdParam(searchParams) : undefined;

  const [activeTab, setActiveTab] = useState<TrashTab>("tasks");
  const [selectedTeamId, setSelectedTeamId] = useState<string | undefined>(undefined);
  const [restoreTeamTarget, setRestoreTeamTarget] = useState<DeletedTeamDto | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  const teamsQuery = useTeams(selectedAdminId, isAdminOrSuperAdmin);
  const teamTrashQuery = useTeamTrash(selectedAdminId, isSuperAdmin && activeTab === "teams");
  const teams = teamsQuery.data ?? [];

  const activeTeamId =
    selectedTeamId && teams.some((t) => t.id === selectedTeamId)
      ? selectedTeamId
      : teams[0]?.id;

  const activeTeamIdRef = useRef<string | undefined>(activeTeamId);
  activeTeamIdRef.current = activeTeamId;
  const selectedAdminIdRef = useRef<string | undefined>(selectedAdminId);
  selectedAdminIdRef.current = selectedAdminId;
  const activeTabRef = useRef<TrashTab>(activeTab);
  activeTabRef.current = activeTab;

  useEffect(() => {
    setSelectedTeamId(undefined);
    setRestoreTeamTarget(null);
    setNotice(null);
    setActionError(null);
  }, [selectedAdminId]);

  useEffect(() => {
    if (activeTabRef.current !== "tasks") {
      return;
    }
    setNotice(null);
    setActionError(null);
  }, [activeTeamId]);

  const trashQuery = useTaskTrash(activeTeamId, isAdminOrSuperAdmin && activeTab === "tasks" && Boolean(activeTeamId));
  const restoreTask = useRestoreTask();
  const restoreTeam = useRestoreTeam();

  if (!isAdminOrSuperAdmin) {
    return (
      <section className="rounded-2xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
        <h1 className="font-[Space_Grotesk] text-lg font-medium text-[var(--md-sys-color-on-surface)]">
          Access denied
        </h1>
        <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
          Only Admins and Super Admins can view or restore deleted tasks.
        </p>
      </section>
    );
  }

  function handleRestoreTask(item: DeletedTaskDto) {
    if (!activeTeamId) {
      return;
    }
    const targetTeamId = activeTeamId;
    setNotice(null);
    setActionError(null);
    restoreTask.mutate(
      { teamId: targetTeamId, taskId: item.id },
      {
        onSuccess: (restored) => {
          if (activeTeamIdRef.current !== targetTeamId) {
            return;
          }
          if (item.assigneeId !== null && restored.assigneeId === null) {
            setNotice(
              "Task restored as Unassigned because the former assignee is no longer active in this team."
            );
          }
        },
        onError: (error) => {
          if (activeTeamIdRef.current !== targetTeamId) {
            return;
          }
          setActionError(error.detail ?? error.title ?? "Could not restore task.");
        }
      }
    );
  }

  function handleRestoreTeam(team: DeletedTeamDto) {
    if (restoreTeam.isPending) {
      return;
    }
    setNotice(null);
    setActionError(null);
    if (!team.adminIsActive) {
      setRestoreTeamTarget(team);
      return;
    }
    const requestAdminId = selectedAdminId;
    restoreTeam.mutate(
      { teamId: team.id, payload: {} },
      {
        onSuccess: (restored) => {
          if (selectedAdminIdRef.current !== requestAdminId || activeTabRef.current !== "teams") {
            return;
          }
          setNotice(`Team "${restored.name}" restored under ${restored.adminEmail}.`);
        },
        onError: (error) => {
          if (selectedAdminIdRef.current !== requestAdminId || activeTabRef.current !== "teams") {
            return;
          }
          setActionError(error.detail ?? error.title ?? "Could not restore team.");
        }
      }
    );
  }

  const deletedTasks = trashQuery.data ?? [];
  const deletedTeams = teamTrashQuery.data ?? [];
  const teamOptions = teams.map((team) => ({ value: team.id, label: team.name }));

  return (
    <section className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <h1 className="font-display text-2xl font-medium text-[var(--md-sys-color-on-surface)]">
          Trash
        </h1>
        {activeTab === "tasks" && !teamsQuery.isError && teams.length > 0 && (
          <div className="flex items-center gap-2 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            <span>Team</span>
            <Select
              ariaLabel="Select team"
              value={activeTeamId ?? ""}
              onValueChange={setSelectedTeamId}
              options={teamOptions}
              disabled={restoreTask.isPending}
              className="w-56"
            />
          </div>
        )}
      </div>

      {isSuperAdmin && (
        <div role="tablist" aria-label="Trash views" className="flex items-center gap-2 border-b border-[var(--md-sys-color-outline-variant)]">
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === "tasks"}
            onClick={() => {
              setNotice(null);
              setActionError(null);
              setActiveTab("tasks");
            }}
            className={[
              "min-h-11 border-b-2 px-4 text-sm font-medium cursor-pointer focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--md-sys-color-primary)]",
              activeTab === "tasks"
                ? "border-[var(--md-sys-color-primary)] text-[var(--md-sys-color-primary)]"
                : "border-transparent text-[var(--md-sys-color-on-surface-variant)] hover:text-[var(--md-sys-color-on-surface)]"
            ].join(" ")}
          >
            Tasks
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === "teams"}
            onClick={() => {
              setNotice(null);
              setActionError(null);
              setActiveTab("teams");
            }}
            className={[
              "min-h-11 border-b-2 px-4 text-sm font-medium cursor-pointer focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--md-sys-color-primary)]",
              activeTab === "teams"
                ? "border-[var(--md-sys-color-primary)] text-[var(--md-sys-color-primary)]"
                : "border-transparent text-[var(--md-sys-color-on-surface-variant)] hover:text-[var(--md-sys-color-on-surface)]"
            ].join(" ")}
          >
            Teams
          </button>
        </div>
      )}

      {notice && (
        <div role="status" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-primary-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-primary-container)]">
          <span>{notice}</span>
          <Button variant="ghost" size="sm" onClick={() => setNotice(null)}>Dismiss</Button>
        </div>
      )}

      {actionError && (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>{actionError}</span>
          <Button variant="ghost" size="sm" onClick={() => setActionError(null)}>Dismiss</Button>
        </div>
      )}

      {activeTab === "tasks" && teamsQuery.isPending && (
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading teams...</p>
      )}

      {activeTab === "tasks" && teamsQuery.isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load teams.</span>
          <Button variant="outline" size="sm" onClick={() => void teamsQuery.refetch()}>
            Retry
          </Button>
        </div>
      )}

      {activeTab === "tasks" && !teamsQuery.isPending && !teamsQuery.isError && teams.length === 0 && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">No teams found.</p>
        </div>
      )}

      {activeTab === "tasks" && !teamsQuery.isError && activeTeamId && trashQuery.isPending && (
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading deleted tasks...</p>
      )}

      {activeTab === "tasks" && !teamsQuery.isError && activeTeamId && trashQuery.isError && (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>Could not load deleted tasks.</span>
          <Button variant="outline" size="sm" onClick={() => void trashQuery.refetch()}>Retry</Button>
        </div>
      )}

      {activeTab === "tasks" && !teamsQuery.isError && activeTeamId && !trashQuery.isPending && !trashQuery.isError && deletedTasks.length === 0 && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Trash is empty for this team.</p>
        </div>
      )}

      {activeTab === "tasks" && !teamsQuery.isError && activeTeamId && !trashQuery.isPending && !trashQuery.isError && deletedTasks.length > 0 && (
        <TrashTable items={deletedTasks} isPending={restoreTask.isPending} onRestore={handleRestoreTask} />
      )}

      {isSuperAdmin && activeTab === "teams" && (
        <DeletedTeamsTable
          items={deletedTeams}
          isPending={teamTrashQuery.isPending}
          isError={teamTrashQuery.isError}
          isRestoring={restoreTeam.isPending}
          onRetry={() => void teamTrashQuery.refetch()}
          onRestore={handleRestoreTeam}
        />
      )}

      <RestoreTeamModal
        team={restoreTeamTarget}
        onClose={() => setRestoreTeamTarget(null)}
        onRestored={(name, targetEmail) => {
          if (activeTabRef.current !== "teams") {
            return;
          }
          setNotice(`Team "${name}" restored under ${targetEmail}.`);
        }}
      />
    </section>
  );
}
