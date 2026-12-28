import { Button } from "../../components/ui/button";
import { Input } from "../../components/ui/input";
import { Select } from "../../components/ui/select";
import type { AssigneeOptionDto, TaskPriority, WorkStatus } from "../../types/api";

const STATUS_FILTER_OPTIONS = [
  { value: "all", label: "All Statuses" },
  { value: "ToDo", label: "To Do" },
  { value: "InProgress", label: "In Progress" },
  { value: "Done", label: "Done" }
];

const PRIORITY_FILTER_OPTIONS = [
  { value: "all", label: "All Priorities" },
  { value: "High", label: "High" },
  { value: "Medium", label: "Medium" },
  { value: "Low", label: "Low" }
];

export interface TaskFiltersBarProps {
  search: string;
  status?: WorkStatus;
  priority?: TaskPriority;
  assigneeId?: string;
  myTasksOnly: boolean;
  assignees: AssigneeOptionDto[];
  assigneesLoading?: boolean;
  assigneesError?: boolean;
  onRetryAssignees?: () => void;
  canManageTasks: boolean;
  showMyTasks: boolean;
  onSearchChange: (value: string) => void;
  onStatusChange: (value?: WorkStatus) => void;
  onPriorityChange: (value?: TaskPriority) => void;
  onAssigneeChange: (value?: string) => void;
  onToggleMyTasks: () => void;
  onClearFilters: () => void;
  onNewTask: () => void;
}

export function TaskFiltersBar({
  search,
  status,
  priority,
  assigneeId,
  myTasksOnly,
  assignees,
  assigneesLoading = false,
  assigneesError = false,
  onRetryAssignees,
  canManageTasks,
  showMyTasks,
  onSearchChange,
  onStatusChange,
  onPriorityChange,
  onAssigneeChange,
  onToggleMyTasks,
  onClearFilters,
  onNewTask
}: TaskFiltersBarProps) {
  const defaultAssigneeLabel = assigneesLoading ? "Loading assignees..." : "All Assignees";
  const assigneeOptions = [
    { value: "all", label: defaultAssigneeLabel },
    ...assignees.map((option) => ({
      value: option.userId,
      label: `${option.email} (${option.roleLabel})`
    }))
  ];

  // Keep an active assignee filter visible while assignees load or fail
  if (
    assigneeId &&
    !myTasksOnly &&
    !assigneeOptions.some((option) => option.value === assigneeId)
  ) {
    const fallbackLabel = assigneesLoading ? "Loading assignee..." : "Selected assignee";
    assigneeOptions.push({ value: assigneeId, label: fallbackLabel });
  }

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-3">
        <div className="relative min-w-52 flex-1">
          <span
            className="material-symbols-rounded pointer-events-none absolute left-3 top-1/2 -translate-y-1/2 text-[var(--md-sys-color-on-surface-variant)]"
            aria-hidden="true"
          >
            search
          </span>
          <Input
            aria-label="Search tasks"
            placeholder="Search task titles..."
            maxLength={200}
            value={search}
            onChange={(event) => onSearchChange(event.target.value)}
            className="rounded-full border-transparent bg-[var(--md-sys-color-surface-container-high)] pl-10"
          />
        </div>

        <div className="w-40">
          <Select
            ariaLabel="Filter by status"
            value={status ?? "all"}
            onValueChange={(value) =>
              onStatusChange(value === "all" ? undefined : (value as WorkStatus))
            }
            options={STATUS_FILTER_OPTIONS}
          />
        </div>

        <div className="w-40">
          <Select
            ariaLabel="Filter by priority"
            value={priority ?? "all"}
            onValueChange={(value) =>
              onPriorityChange(value === "all" ? undefined : (value as TaskPriority))
            }
            options={PRIORITY_FILTER_OPTIONS}
          />
        </div>

        <div className="w-52">
          <Select
            ariaLabel="Filter by assignee"
            value={myTasksOnly ? "all" : (assigneeId ?? "all")}
            disabled={myTasksOnly || assigneesLoading}
            onValueChange={(value) => onAssigneeChange(value === "all" ? undefined : value)}
            options={assigneeOptions}
          />
        </div>

        {showMyTasks && (
          <Button
            variant={myTasksOnly ? "tonal" : "outline"}
            size="sm"
            aria-pressed={myTasksOnly}
            onClick={onToggleMyTasks}
          >
            My Tasks
          </Button>
        )}

        <Button variant="ghost" size="sm" onClick={onClearFilters}>
          Clear filters
        </Button>

        {canManageTasks && (
          <Button size="sm" onClick={onNewTask}>
            <span className="material-symbols-rounded text-base" aria-hidden="true">add</span>
            New Task
          </Button>
        )}
      </div>

      {assigneesError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-xs text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load assignees.</span>
          {onRetryAssignees && (
            <Button variant="outline" size="sm" onClick={onRetryAssignees}>
              Retry
            </Button>
          )}
        </div>
      )}
    </div>
  );
}
