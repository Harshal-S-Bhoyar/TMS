import { useEffect, useRef, useState } from "react";
import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import type { TaskDto } from "../../types/api";
import { StatusDropdown } from "./StatusDropdown";
import {
  formatDateTime,
  formatDueDate,
  formatStatusAttribution,
  formatStatusLabel,
  getPriorityVariant
} from "./taskColumns";

interface TaskDetailModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  teamId: string;
  task: TaskDto | null;
  currentUserId: string;
  canManageTasks: boolean;
  taskMissingFromList: boolean;
  onEdit: (task: TaskDto) => void;
  onDelete?: (task: TaskDto) => void;
  onStatusSuccess?: (task: TaskDto) => void;
}

export function TaskDetailModal({
  open,
  onOpenChange,
  teamId,
  task,
  currentUserId,
  canManageTasks,
  taskMissingFromList,
  onEdit,
  onDelete,
  onStatusSuccess
}: TaskDetailModalProps) {
  const [modalError, setModalError] = useState<string | null>(null);
  const isAssignee = task?.assigneeId === currentUserId;
  const openingKey = `${open}:${task?.id ?? ""}:${isAssignee}`;
  const prevOpeningKeyRef = useRef(openingKey);
  const openingIdRef = useRef(0);
  if (prevOpeningKeyRef.current !== openingKey) {
    prevOpeningKeyRef.current = openingKey;
    openingIdRef.current += 1;
  }
  const activeOpening = openingIdRef.current;

  useEffect(() => {
    setModalError(null);
  }, [openingKey]);

  if (!task) {
    return null;
  }

  let statusVariant: "success" | "warning" | "neutral" = "neutral";
  if (task.status === "Done") {
    statusVariant = "success";
  } else if (task.status === "InProgress") {
    statusVariant = "warning";
  }

  return (
    <Dialog
      open={open}
      onOpenChange={onOpenChange}
      title={task.title}
      description="Task details"
    >
      <div className="flex flex-col gap-4 text-sm">
        {taskMissingFromList && (
          <div
            role="alert"
            className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-xs text-[var(--md-sys-color-on-error-container)]"
          >
            This task is no longer visible in the current list view. Showing last loaded snapshot.
          </div>
        )}

        {modalError && (
          <div
            role="alert"
            className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-xs text-[var(--md-sys-color-on-error-container)]"
          >
            <span>{modalError}</span>
            <Button variant="ghost" size="sm" onClick={() => setModalError(null)}>
              Dismiss
            </Button>
          </div>
        )}

        <div>
          <p className="mb-1 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            Description
          </p>
          <div className="max-h-60 overflow-y-auto whitespace-pre-wrap break-words rounded-lg border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-3 text-[var(--md-sys-color-on-surface)]">
            {task.description && task.description.trim().length > 0
              ? task.description
              : "No description provided."}
          </div>
        </div>

        <div className="grid grid-cols-2 gap-3">
          <div>
            <p className="mb-1 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Status
            </p>
            {isAssignee ? (
              <StatusDropdown
                teamId={teamId}
                task={task}
                currentUserId={currentUserId}
                disabled={taskMissingFromList}
                onError={(message) => {
                  if (openingIdRef.current === activeOpening) {
                    setModalError(message);
                  }
                }}
                onSuccess={(updated) => {
                  if (openingIdRef.current === activeOpening) {
                    setModalError(null);
                  }
                  onStatusSuccess?.(updated);
                }}
              />
            ) : (
              <Badge variant={statusVariant}>{formatStatusLabel(task.status)}</Badge>
            )}
          </div>

          <div>
            <p className="mb-1 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Priority
            </p>
            <Badge variant={getPriorityVariant(task.priority)}>{task.priority}</Badge>
          </div>

          <div className="min-w-0">
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Assignee
            </p>
            <p className="break-all text-[var(--md-sys-color-on-surface)]">
              {task.assigneeEmail ?? "Unassigned"}
            </p>
          </div>

          <div>
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Due Date
            </p>
            <p className="tabular-nums text-[var(--md-sys-color-on-surface)]">
              {formatDueDate(task.dueDate)}
            </p>
          </div>

          <div>
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Created By
            </p>
            <p className="break-all text-[var(--md-sys-color-on-surface)]">{task.createdByEmail}</p>
          </div>

          <div>
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Created At
            </p>
            <p className="tabular-nums text-[var(--md-sys-color-on-surface)]">
              {formatDateTime(task.createdAt)}
            </p>
          </div>

          <div className="col-span-2">
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Last Updated
            </p>
            <p className="tabular-nums text-[var(--md-sys-color-on-surface)]">
              {formatDateTime(task.updatedAt)}
            </p>
          </div>

          <div className="col-span-2">
            <p className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Last Status Change
            </p>
            <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
              {formatStatusAttribution(task)}
            </p>
          </div>
        </div>

        <div className="flex justify-end gap-2 pt-2">
          {canManageTasks && onDelete && (
            <span title={task.status === "Done" ? "Completed tasks cannot be deleted." : undefined}>
              <Button
                variant="danger"
                disabled={taskMissingFromList || task.status === "Done"}
                onClick={() => onDelete(task)}
              >
                Delete Task
              </Button>
            </span>
          )}
          {canManageTasks && (
            <Button
              variant="outline"
              disabled={taskMissingFromList}
              onClick={() => onEdit(task)}
            >
              Edit Task
            </Button>
          )}
          <Button onClick={() => onOpenChange(false)}>Close</Button>
        </div>
      </div>
    </Dialog>
  );
}
