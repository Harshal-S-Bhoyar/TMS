import { useEffect, useMemo, useState } from "react";
import { tableFeatures, useTable } from "@tanstack/react-table";
import { Navigate, useParams, useSearchParams } from "react-router-dom";
import { ConfirmDialog } from "../../components/ConfirmDialog";
import { StatusChip } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow
} from "../../components/ui/table";
import { parseAdminIdParam, withAdminId } from "../../lib/adminFilter";
import type { TaskDto, TaskPriority, TeamDto, UserDto, WorkStatus } from "../../types/api";
import { useCurrentUser } from "../auth/useCurrentUser";
import { useTeams } from "../teams/useTeams";
import { buildTaskColumns } from "./taskColumns";
import { compareRowVersions } from "./taskCache";
import { TaskDetailModal } from "./TaskDetailModal";
import { TaskFiltersBar } from "./TaskFiltersBar";
import { TaskFormModal } from "./TaskFormModal";
import { useDeleteTask, useTeamAssignees, useTeamTasks } from "./useTeamTasks";

type TaskModalMode = "closed" | "detail" | "form";

const features = tableFeatures({});
const PAGE_SIZE = 20;

function keepNewerTaskSnapshot(prev: TaskDto | null, incoming: TaskDto): TaskDto | null {
  if (!prev || prev.id !== incoming.id) {
    return prev;
  }

  const comparison = compareRowVersions(incoming.rowVersion, prev.rowVersion);
  if (comparison === null) {
    console.error("Invalid rowVersion while updating task snapshot.", {
      taskId: incoming.id,
      teamId: incoming.teamId
    });
    return incoming;
  }

  if (comparison > 0) {
    return incoming;
  }

  return prev;
}

export function TaskTablePage() {
  const { teamId } = useParams<{ teamId: string }>();
  const [searchParams] = useSearchParams();
  const { data: currentUser } = useCurrentUser();
  const isSuperAdmin = currentUser?.role === "SuperAdmin";
  const selectedAdminId = isSuperAdmin ? parseAdminIdParam(searchParams) : undefined;
  const teamsQuery = useTeams(selectedAdminId, Boolean(currentUser));
  const teams = teamsQuery.data ?? [];

  if (!teamId) {
    if (teamsQuery.isPending) {
      return <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading teams...</p>;
    }
    if (teamsQuery.isError) {
      return (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>Could not load your teams.</span>
          <Button variant="outline" size="sm" onClick={() => void teamsQuery.refetch()}>
            Retry
          </Button>
        </div>
      );
    }
    if (teams.length === 0) {
      return (
        <section className="rounded-2xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
          <h1 className="text-lg font-medium text-[var(--md-sys-color-on-surface)]">No teams yet</h1>
          <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            You have not been assigned to any team yet.
          </p>
        </section>
      );
    }
    return <Navigate to={withAdminId(`/teams/${teams[0].id}/tasks`, selectedAdminId)} replace />;
  }

  // Keying by teamId resets filters, pagination, and modal state without a stale-filter fetch
  return (
    <TeamTasksView
      key={teamId}
      teamId={teamId}
      currentUser={currentUser}
      teams={teams}
      teamsError={teamsQuery.isError}
      onRetryTeams={() => void teamsQuery.refetch()}
    />
  );
}

interface TeamTasksViewProps {
  teamId: string;
  currentUser: UserDto | null | undefined;
  teams: TeamDto[];
  teamsError: boolean;
  onRetryTeams: () => void;
}

function TeamTasksView({
  teamId,
  currentUser,
  teams,
  teamsError,
  onRetryTeams
}: TeamTasksViewProps) {
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState<WorkStatus | undefined>(undefined);
  const [priority, setPriority] = useState<TaskPriority | undefined>(undefined);
  const [assigneeId, setAssigneeId] = useState<string | undefined>(undefined);
  const [myTasksOnly, setMyTasksOnly] = useState(false);
  const [page, setPage] = useState(1);
  const [statusError, setStatusError] = useState<{ taskId?: string; message: string } | null>(null);
  const [modalMode, setModalMode] = useState<TaskModalMode>("closed");
  const [selectedTaskSnapshot, setSelectedTaskSnapshot] = useState<TaskDto | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<TaskDto | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const deleteTask = useDeleteTask(teamId);

  const activeTeam = teams.find((team) => team.id === teamId) ?? null;
  const canManageTasks =
    currentUser?.role === "SuperAdmin" ||
    currentUser?.role === "Admin" ||
    activeTeam?.leadUserId === currentUser?.id;

  const hasUser = Boolean(currentUser);
  const isAdminOrSuperAdmin =
    currentUser?.role === "Admin" || currentUser?.role === "SuperAdmin";

  const effectiveAssigneeId = myTasksOnly ? currentUser?.id : assigneeId;
  const tasksQuery = useTeamTasks(teamId, {
    status,
    priority,
    assigneeId: effectiveAssigneeId,
    search,
    sortBy: "dueDate",
    sortDir: "asc",
    page,
    pageSize: PAGE_SIZE
  });
  const assignQuery = useTeamAssignees(
    teamId,
    false,
    hasUser && (isAdminOrSuperAdmin || (canManageTasks && modalMode === "form"))
  );
  const filterOnlyQuery = useTeamAssignees(teamId, true, hasUser && !isAdminOrSuperAdmin);
  const filterAssigneesQuery = isAdminOrSuperAdmin ? assignQuery : filterOnlyQuery;

  const columns = useMemo(
    () =>
      buildTaskColumns({
        teamId,
        currentUserId: currentUser?.id ?? "",
        canManageTasks,
        onOpenDetail: (task) => {
          setSelectedTaskSnapshot(task);
          setModalMode("detail");
        },
        onEdit: (task) => {
          setSelectedTaskSnapshot(task);
          setModalMode("form");
        },
        onDelete: (task) => {
          setDeleteError(null);
          setDeleteTarget(task);
        },
        onStatusError: (message, taskId) => setStatusError({ taskId, message }),
        onStatusSuccess: (taskId) =>
          setStatusError((prev) => (prev?.taskId === taskId ? null : prev))
      }),
    [teamId, currentUser?.id, canManageTasks]
  );

  const rows = tasksQuery.data?.items ?? [];
  const totalCount = tasksQuery.data?.totalCount ?? 0;
  const totalPages = Math.max(1, Math.ceil(totalCount / PAGE_SIZE));

  useEffect(() => {
    if (!tasksQuery.isPending && !tasksQuery.isError && totalCount > 0 && page > totalPages) {
      setPage(totalPages);
    }
  }, [tasksQuery.isPending, tasksQuery.isError, totalCount, page, totalPages]);

  const selectedTaskFromRows =
    selectedTaskSnapshot === null
      ? null
      : (rows.find((item) => item.id === selectedTaskSnapshot.id) ?? null);
  const selectedTask = selectedTaskFromRows ?? selectedTaskSnapshot;
  const taskMissingFromList =
    selectedTaskSnapshot !== null &&
    !tasksQuery.isPending &&
    !tasksQuery.isError &&
    selectedTaskFromRows === null;

  // Keep fallback snapshot synced with live row updates before a task leaves the filtered list
  useEffect(() => {
    if (!selectedTaskFromRows) {
      return;
    }

    setSelectedTaskSnapshot((prev) => keepNewerTaskSnapshot(prev, selectedTaskFromRows));
  }, [selectedTaskFromRows]);

  const table = useTable({ features, data: rows, columns });

  function handleToggleMyTasks() {
    if (myTasksOnly) {
      setAssigneeId(undefined);
      setMyTasksOnly(false);
    } else {
      setMyTasksOnly(true);
    }
    setPage(1);
  }

  function handleClearFilters() {
    setSearch("");
    setStatus(undefined);
    setPriority(undefined);
    setAssigneeId(undefined);
    setMyTasksOnly(false);
    setPage(1);
  }

  const counts = tasksQuery.data?.statusCounts ?? { toDo: 0, inProgress: 0, done: 0 };
  const loadErrorMessage = tasksQuery.error?.detail ?? tasksQuery.error?.title ?? "Could not load tasks.";

  return (
    <section className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h1 className="font-display text-2xl font-medium text-[var(--md-sys-color-on-surface)]">
          {activeTeam ? activeTeam.name : "Team tasks"}
        </h1>
        <div className="flex flex-wrap items-center gap-2 tabular-nums">
          <StatusChip status="ToDo" label={`To Do: ${counts.toDo}`} />
          <StatusChip status="InProgress" label={`In Progress: ${counts.inProgress}`} />
          <StatusChip status="Done" label={`Done: ${counts.done}`} />
        </div>
      </div>

      {teamsError && (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>Could not load team details.</span>
          <Button variant="outline" size="sm" onClick={onRetryTeams}>Retry</Button>
        </div>
      )}

      {statusError && (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>{statusError.message}</span>
          <Button variant="ghost" size="sm" onClick={() => setStatusError(null)}>Dismiss</Button>
        </div>
      )}

      {tasksQuery.isError && (
        <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
          <span>{loadErrorMessage}</span>
          <Button variant="outline" size="sm" onClick={() => void tasksQuery.refetch()}>Retry</Button>
        </div>
      )}

      <TaskFiltersBar
        search={search}
        status={status}
        priority={priority}
        assigneeId={assigneeId}
        myTasksOnly={myTasksOnly}
        assignees={filterAssigneesQuery.data ?? []}
        assigneesLoading={filterAssigneesQuery.isPending}
        assigneesError={filterAssigneesQuery.isError}
        onRetryAssignees={() => void filterAssigneesQuery.refetch()}
        canManageTasks={canManageTasks}
        showMyTasks={currentUser?.role !== "SuperAdmin"}
        onSearchChange={(val) => { setSearch(val); setPage(1); }}
        onStatusChange={(val) => { setStatus(val); setPage(1); }}
        onPriorityChange={(val) => { setPriority(val); setPage(1); }}
        onAssigneeChange={(val) => { setAssigneeId(val); setPage(1); }}
        onToggleMyTasks={handleToggleMyTasks}
        onClearFilters={handleClearFilters}
        onNewTask={() => { setSelectedTaskSnapshot(null); setModalMode("form"); }}
      />

      {(tasksQuery.isPending || (tasksQuery.isFetching && rows.length === 0 && totalCount > 0)) && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] p-4">
          <p className="sr-only">Loading tasks...</p>
          <div className="flex flex-col gap-3" aria-hidden="true">
            <div className="h-9 rounded bg-[var(--md-sys-color-surface-container-low)]" />
            <div className="h-11 rounded bg-[var(--md-sys-color-surface-container)]" />
            <div className="h-11 rounded bg-[var(--md-sys-color-surface-container)]" />
            <div className="h-11 rounded bg-[var(--md-sys-color-surface-container)]" />
          </div>
        </div>
      )}

      {!tasksQuery.isPending && !tasksQuery.isError && rows.length === 0 && totalCount === 0 && (
        <div className="flex flex-col items-center gap-3 rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">No tasks match your filters.</p>
          <Button variant="outline" size="sm" onClick={handleClearFilters}>Clear filters</Button>
        </div>
      )}

      {!tasksQuery.isError && rows.length > 0 && (
        <>
          <Table>
            <TableHeader>
              {table.getHeaderGroups().map((headerGroup) => (
                <TableRow key={headerGroup.id}>
                  {headerGroup.headers.map((header) => (
                    <TableHead key={header.id}>
                      {header.isPlaceholder ? null : <table.FlexRender header={header} />}
                    </TableHead>
                  ))}
                </TableRow>
              ))}
            </TableHeader>
            <TableBody>
              {table.getRowModel().rows.map((row) => (
                <TableRow
                  key={row.id}
                  className="cursor-pointer"
                  onClick={(event) => {
                    if (!event.currentTarget.contains(event.target as Node)) {
                      return;
                    }
                    setSelectedTaskSnapshot(row.original);
                    setModalMode("detail");
                  }}
                >
                  {row.getAllCells().map((cell) => (
                    <TableCell key={cell.id}><table.FlexRender cell={cell} /></TableCell>
                  ))}
                </TableRow>
              ))}
            </TableBody>
          </Table>

          <div className="flex items-center justify-between gap-3">
            <span className="text-xs text-[var(--md-sys-color-on-surface-variant)] tabular-nums">
              Page {page} of {totalPages} ({totalCount} total)
            </span>
            <div className="flex items-center gap-2">
              <Button variant="outline" size="sm" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>Prev</Button>
              <Button variant="outline" size="sm" disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)}>Next</Button>
            </div>
          </div>
        </>
      )}

      <TaskDetailModal
        open={modalMode === "detail"}
        onOpenChange={(open) => {
          if (!open) {
            setModalMode("closed");
          }
        }}
        teamId={teamId}
        task={selectedTask}
        currentUserId={currentUser?.id ?? ""}
        canManageTasks={canManageTasks}
        taskMissingFromList={modalMode === "detail" && taskMissingFromList}
        onEdit={(task) => {
          setSelectedTaskSnapshot(task);
          setModalMode("form");
        }}
        onDelete={(task) => {
          setModalMode("closed");
          setDeleteError(null);
          setDeleteTarget(task);
        }}
        onStatusSuccess={(updated) => {
          setStatusError((prev) => (prev?.taskId === updated.id ? null : prev));
          setSelectedTaskSnapshot((prev) => keepNewerTaskSnapshot(prev, updated));
        }}
      />

      <TaskFormModal
        open={modalMode === "form"}
        onOpenChange={(open) => {
          if (!open) {
            setModalMode("closed");
          }
        }}
        teamId={teamId}
        task={modalMode === "form" ? selectedTask : null}
        assignees={assignQuery.data ?? []}
        assigneesLoading={assignQuery.isPending}
        assigneesError={assignQuery.isError}
        assigneesLoaded={assignQuery.isSuccess}
        onRetryAssignees={() => void assignQuery.refetch()}
        taskMissingFromList={modalMode === "form" && taskMissingFromList}
      />

      <ConfirmDialog
        open={deleteTarget !== null}
        title="Delete task"
        description={
          deleteTarget
            ? `Move "${deleteTarget.title}" to Trash? An Admin can restore it later.`
            : ""
        }
        confirmLabel="Delete"
        isPending={deleteTask.isPending}
        errorMessage={deleteError}
        onCancel={() => {
          setDeleteError(null);
          setDeleteTarget(null);
        }}
        onConfirm={() => {
          if (!deleteTarget) {
            return;
          }
          setDeleteError(null);
          deleteTask.mutate(deleteTarget.id, {
            onSuccess: () => {
              setDeleteTarget(null);
              setSelectedTaskSnapshot(null);
            },
            onError: (error) => {
              setDeleteError(error.detail ?? error.title ?? "Could not delete task.");
            }
          });
        }}
      />
    </section>
  );
}
