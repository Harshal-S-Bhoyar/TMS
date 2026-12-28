import type { ColumnDef } from "@tanstack/react-table";
import { PriorityChip } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import type { TaskDto, TaskPriority, WorkStatus } from "../../types/api";
import { StatusDropdown } from "./StatusDropdown";

export function formatStatusLabel(status: WorkStatus): string {
  if (status === "ToDo") {
    return "To Do";
  }
  if (status === "InProgress") {
    return "In Progress";
  }
  return "Done";
}

export function getPriorityVariant(priority: TaskPriority): "error" | "warning" | "neutral" {
  if (priority === "High") {
    return "error";
  }
  if (priority === "Medium") {
    return "warning";
  }
  return "neutral";
}

export function formatDueDate(isoString: string | null): string {
  if (!isoString) {
    return "—";
  }
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) {
    return "—";
  }
  return date.toLocaleDateString(undefined, {
    year: "numeric",
    month: "short",
    day: "numeric",
    timeZone: "UTC"
  });
}

export function formatDateTime(isoString: string | null): string {
  if (!isoString) {
    return "—";
  }
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) {
    return "—";
  }
  return date.toLocaleString(undefined, {
    year: "numeric",
    month: "short",
    day: "numeric",
    hour: "numeric",
    minute: "2-digit"
  });
}

export function formatStatusAttribution(task: TaskDto): string {
  if (!task.lastStatusChangedAt || !task.lastStatusChangedByEmail || !task.lastStatusChangedFrom) {
    return "—";
  }
  const date = new Date(task.lastStatusChangedAt);
  const timeText = Number.isNaN(date.getTime())
    ? task.lastStatusChangedAt
    : date.toLocaleString(undefined, {
        month: "short",
        day: "numeric",
        hour: "numeric",
        minute: "2-digit"
      });
  const fromLabel = formatStatusLabel(task.lastStatusChangedFrom);
  const toLabel = formatStatusLabel(task.status);
  return `${task.lastStatusChangedByEmail} changed ${fromLabel} → ${toLabel} at ${timeText}`;
}

export interface BuildTaskColumnsParams {
  teamId: string;
  currentUserId: string;
  canManageTasks: boolean;
  onOpenDetail: (task: TaskDto) => void;
  onEdit: (task: TaskDto) => void;
  onDelete?: (task: TaskDto) => void;
  onStatusError: (message: string, taskId?: string) => void;
  onStatusSuccess?: (taskId: string) => void;
}

export function buildTaskColumns({
  teamId,
  currentUserId,
  canManageTasks,
  onOpenDetail,
  onEdit,
  onDelete,
  onStatusError,
  onStatusSuccess
}: BuildTaskColumnsParams): ColumnDef<Record<string, never>, TaskDto, unknown>[] {
  const columns: ColumnDef<Record<string, never>, TaskDto, unknown>[] = [
    {
      id: "title",
      header: "Title",
      cell: ({ row }) => (
        <div className="max-w-xs">
          <button
            type="button"
            onClick={(event) => {
              event.stopPropagation();
              onOpenDetail(row.original);
            }}
            className="block max-w-full cursor-pointer truncate text-left font-medium text-[var(--md-sys-color-on-surface)] hover:text-[var(--md-sys-color-primary)] hover:underline"
          >
            {row.original.title}
          </button>
          {row.original.description && (
            <p className="truncate text-xs text-[var(--md-sys-color-on-surface-variant)]">
              {row.original.description}
            </p>
          )}
        </div>
      )
    },
    {
      id: "status",
      header: "Status",
      cell: ({ row }) => (
        // Keep propagation stop wrapper so StatusDropdown clicks do not trigger row click (Choice 4A)
        <>
          {/* unslop-anything-ignore clickable-div */}
          <div
            onClick={(event) => event.stopPropagation()}
            onKeyDown={(event) => event.stopPropagation()}
          >
            <StatusDropdown
              teamId={teamId}
              task={row.original}
              currentUserId={currentUserId}
              onError={(message) => onStatusError(message, row.original.id)}
              onSuccess={(updated) => onStatusSuccess?.(updated.id)}
            />
          </div>
        </>
      )
    },
    {
      id: "priority",
      header: "Priority",
      cell: ({ row }) => <PriorityChip priority={row.original.priority} />
    },
    {
      id: "assignee",
      header: "Assignee",
      cell: ({ row }) => (
        <span className="text-sm text-[var(--md-sys-color-on-surface)]">
          {row.original.assigneeEmail ?? "Unassigned"}
        </span>
      )
    },
    {
      id: "dueDate",
      header: "Due Date",
      cell: ({ row }) => (
        <span className="whitespace-nowrap text-sm tabular-nums text-[var(--md-sys-color-on-surface)]">
          {formatDueDate(row.original.dueDate)}
        </span>
      )
    },
    {
      id: "lastStatusChange",
      header: "Last Status Change",
      cell: ({ row }) => (
        <span className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
          {formatStatusAttribution(row.original)}
        </span>
      )
    }
  ];

  if (canManageTasks) {
    columns.push({
      id: "actions",
      header: "Actions",
      cell: ({ row }) => {
        const isDone = row.original.status === "Done";
        return (
          <div className="flex items-center gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={(event) => {
                event.stopPropagation();
                onEdit(row.original);
              }}
            >
              Edit
            </Button>
            {onDelete && (
              <span title={isDone ? "Completed tasks cannot be deleted." : undefined}>
                <Button
                  variant="outline-danger"
                  size="sm"
                  disabled={isDone}
                  onClick={(event) => {
                    event.stopPropagation();
                    onDelete(row.original);
                  }}
                >
                  Delete
                </Button>
              </span>
            )}
          </div>
        );
      }
    });
  }

  return columns;
}
