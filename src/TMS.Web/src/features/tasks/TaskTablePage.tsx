import { useEffect, useMemo, useState } from "react";
import { tableFeatures, useTable } from "@tanstack/react-table";
import { Navigate, useParams, useSearchParams } from "react-router-dom";
import { Badge } from "../../components/ui/badge";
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
import { TaskFiltersBar } from "./TaskFiltersBar";
import { TaskFormModal } from "./TaskFormModal";
import { useTeamAssignees, useTeamTasks } from "./useTeamTasks";

const features = tableFeatures({});
const PAGE_SIZE = 20;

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
  const [statusError, setStatusError] = useState<string | null>(null);
  const [modalOpen, setModalOpen] = useState(false);
  const [editingTaskSnapshot, setEditingTaskSnapshot] = useState<TaskDto | null>(null);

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
    hasUser && (isAdminOrSuperAdmin || (canManageTasks && modalOpen))
  );
  const filterOnlyQuery = useTeamAssignees(teamId, true, hasUser && !isAdminOrSuperAdmin);
  const filterAssigneesQuery = isAdminOrSuperAdmin ? assignQuery : filterOnlyQuery;
  const modalAssigneesQuery = assignQuery;

  const columns = useMemo(
    () =>
      buildTaskColumns({
        teamId,
        currentUserId: currentUser?.id ?? "",
        canManageTasks,
        onEdit: (task) => {
          setEditingTaskSnapshot(task);
          setModalOpen(true);
        },
        onStatusError: (message) => setStatusError(message)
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

  const editingTaskFromRows =
    editingTaskSnapshot === null
      ? null
      : (rows.find((item) => item.id === editingTaskSnapshot.id) ?? null);
  const editingTask = editingTaskFromRows ?? editingTaskSnapshot;
  const taskMissingFromList =
    editingTaskSnapshot !== null &&
    !tasksQuery.isPending &&
    !tasksQuery.isError &&
    editingTaskFromRows === null;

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
        <div>
          <h1 className="font-[Space_Grotesk] text-2xl font-medium text-[var(--md-sys-color-on-surface)]">
            {activeTeam ? activeTeam.name : "Team tasks"}
          </h1>
          <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            Track work items, assignees, due dates, and status changes.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Badge variant="neutral">To Do: {counts.toDo}</Badge>
          <Badge variant="warning">In Progress: {counts.inProgress}</Badge>
          <Badge variant="success">Done: {counts.done}</Badge>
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
          <span>{statusError}</span>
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
        onNewTask={() => { setEditingTaskSnapshot(null); setModalOpen(true); }}
      />

      {(tasksQuery.isPending || (tasksQuery.isFetching && rows.length === 0 && totalCount > 0)) && (
        <p className="py-6 text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading tasks...</p>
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
                <TableRow key={row.id}>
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

      <TaskFormModal
        open={modalOpen}
        onOpenChange={setModalOpen}
        teamId={teamId}
        task={editingTask}
        assignees={modalAssigneesQuery.data ?? []}
        assigneesLoading={modalAssigneesQuery.isPending}
        assigneesError={modalAssigneesQuery.isError}
        assigneesLoaded={modalAssigneesQuery.isSuccess}
        onRetryAssignees={() => void modalAssigneesQuery.refetch()}
        taskMissingFromList={taskMissingFromList}
      />
    </section>
  );
}
