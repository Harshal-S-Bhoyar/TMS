import { useEffect, useState, type FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Input } from "../../components/ui/input";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { AssigneeOptionDto, TaskDto, TaskPriority } from "../../types/api";
import { useCreateTask, useUpdateTask } from "./useTeamTasks";

const PRIORITY_OPTIONS = [
  { value: "Low", label: "Low" },
  { value: "Medium", label: "Medium" },
  { value: "High", label: "High" }
];

const UNASSIGNED_SENTINEL = "unassigned";

export interface TaskFormModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  teamId: string;
  task: TaskDto | null;
  assignees: AssigneeOptionDto[];
  assigneesLoading?: boolean;
  assigneesError?: boolean;
  assigneesLoaded?: boolean;
  onRetryAssignees?: () => void;
  taskMissingFromList?: boolean;
}

function toDateInputValue(isoString: string | null): string {
  if (!isoString) {
    return "";
  }
  return isoString.slice(0, 10);
}

function formatApiError(error: ApiError): string {
  if (error.detail) {
    return error.detail;
  }
  if (error.title) {
    return error.title;
  }
  return "Could not save task. Please try again.";
}

export function TaskFormModal({
  open,
  onOpenChange,
  teamId,
  task,
  assignees,
  assigneesLoading = false,
  assigneesError = false,
  assigneesLoaded,
  onRetryAssignees,
  taskMissingFromList = false
}: TaskFormModalProps) {
  const isEdit = task !== null;
  const createTask = useCreateTask(teamId);
  const updateTask = useUpdateTask(teamId);

  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [priority, setPriority] = useState<TaskPriority>("Medium");
  const [assigneeValue, setAssigneeValue] = useState(UNASSIGNED_SENTINEL);
  const [dueDate, setDueDate] = useState("");
  const [draftRowVersion, setDraftRowVersion] = useState<string | null>(null);
  const [formError, setFormError] = useState<string | null>(null);

  function loadTaskIntoDraft(source: TaskDto) {
    setFormError(null);
    setTitle(source.title);
    setDescription(source.description ?? "");
    setPriority(source.priority);
    setAssigneeValue(source.assigneeId ?? UNASSIGNED_SENTINEL);
    setDueDate(toDateInputValue(source.dueDate));
    setDraftRowVersion(source.rowVersion);
  }

  const taskId = task?.id ?? null;
  useEffect(() => {
    if (!open) {
      return;
    }
    if (task) {
      loadTaskIntoDraft(task);
      return;
    }
    setFormError(null);
    setTitle("");
    setDescription("");
    setPriority("Medium");
    setAssigneeValue(UNASSIGNED_SENTINEL);
    setDueDate("");
    setDraftRowVersion(null);
    // Reset draft + pinned rowVersion only when opening or switching tasks
  }, [open, taskId]);

  const isAssigneesLoaded = assigneesLoaded ?? (!assigneesLoading && !assigneesError);
  const assigneeOptions = [
    { value: UNASSIGNED_SENTINEL, label: "Unassigned" },
    ...assignees.map((option) => ({
      value: option.userId,
      label: `${option.email} (${option.roleLabel})`
    }))
  ];

  // Preserve existing assignee label; only append "(Not in team)" once the pool has loaded
  if (
    task?.assigneeId &&
    task.assigneeEmail &&
    !assigneeOptions.some((option) => option.value === task.assigneeId)
  ) {
    const fallbackLabel = isAssigneesLoaded
      ? `${task.assigneeEmail} (Not in team)`
      : task.assigneeEmail;
    assigneeOptions.push({
      value: task.assigneeId,
      label: fallbackLabel
    });
  }

  const isPending = createTask.isPending || updateTask.isPending;
  const hasNewerServerVersion =
    isEdit &&
    task !== null &&
    draftRowVersion !== null &&
    task.rowVersion !== draftRowVersion;

  function handleOpenChange(nextOpen: boolean) {
    if (isPending) {
      return;
    }
    onOpenChange(nextOpen);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (hasNewerServerVersion || taskMissingFromList) {
      return;
    }
    setFormError(null);

    const trimmedTitle = title.trim();
    if (trimmedTitle.length === 0) {
      setFormError("Title is required.");
      return;
    }
    if (trimmedTitle.length > 200) {
      setFormError("Title must be 200 characters or fewer.");
      return;
    }
    if (description.trim().length > 2000) {
      setFormError("Description must be 2000 characters or fewer.");
      return;
    }

    const assigneeId = assigneeValue === UNASSIGNED_SENTINEL ? null : assigneeValue;
    const dueDateIso = dueDate ? `${dueDate}T00:00:00Z` : null;
    const trimmedDescription = description.trim().length > 0 ? description.trim() : null;

    try {
      if (isEdit && task) {
        // Always send the pinned draftRowVersion so background refetches never cause a silent overwrite
        await updateTask.mutateAsync({
          taskId: task.id,
          payload: {
            title: trimmedTitle,
            description: trimmedDescription,
            priority,
            assigneeId,
            dueDate: dueDateIso,
            rowVersion: draftRowVersion ?? task.rowVersion
          }
        });
      } else {
        await createTask.mutateAsync({
          title: trimmedTitle,
          description: trimmedDescription,
          priority,
          assigneeId,
          dueDate: dueDateIso
        });
      }
      onOpenChange(false);
    } catch (error) {
      setFormError(formatApiError(error as ApiError));
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={handleOpenChange}
      title={isEdit ? "Edit task" : "Create task"}
      description={
        isEdit
          ? "Update details or reassign this task. Status can only be changed by the assignee."
          : "New tasks start in To Do status."
      }
    >
      <form className="flex flex-col gap-4" onSubmit={(event) => void handleSubmit(event)}>
        {taskMissingFromList && (
          <div
            role="alert"
            className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            This task is no longer in the current list. Close and reload to check its latest state.
          </div>
        )}

        {!taskMissingFromList && hasNewerServerVersion && task && (
          <div
            role="alert"
            className="flex flex-col gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            <span>This task was updated on the server. Load the latest version before saving.</span>
            <div>
              <Button variant="outline" size="sm" onClick={() => loadTaskIntoDraft(task)}>
                Load latest
              </Button>
            </div>
          </div>
        )}

        {formError && (
          <div
            role="alert"
            className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            {formError}
          </div>
        )}

        <div>
          <label htmlFor="task-title" className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            Title
          </label>
          <Input
            id="task-title"
            value={title}
            onChange={(event) => setTitle(event.target.value)}
            maxLength={200}
            placeholder="e.g., Prepare sprint review"
          />
        </div>

        <div>
          <label htmlFor="task-description" className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            Description
          </label>
          <textarea
            id="task-description"
            rows={3}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
            maxLength={2000}
            placeholder="Optional details"
            className="w-full rounded border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus-visible:border-[var(--md-sys-color-primary)] focus-visible:outline-2 focus-visible:outline-offset-0 focus-visible:outline-[var(--md-sys-color-primary)]"
          />
        </div>

        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <div>
            <label htmlFor="task-priority" className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Priority
            </label>
            <Select
              id="task-priority"
              ariaLabel="Priority"
              value={priority}
              onValueChange={(value) => setPriority(value as TaskPriority)}
              options={PRIORITY_OPTIONS}
            />
          </div>

          <div>
            <label htmlFor="task-due-date" className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Due Date
            </label>
            <Input
              id="task-due-date"
              type="date"
              value={dueDate}
              onChange={(event) => setDueDate(event.target.value)}
            />
          </div>
        </div>

        <div>
          <label htmlFor="task-assignee" className="mb-1 block text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            Assignee
          </label>
          <Select
            id="task-assignee"
            ariaLabel="Assignee"
            value={assigneeValue}
            disabled={assigneesLoading}
            onValueChange={setAssigneeValue}
            options={assigneeOptions}
          />
          {assigneesError && (
            <div
              role="alert"
              className="mt-2 flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-xs text-[var(--md-sys-color-on-error-container)]"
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

        <div className="flex justify-end gap-2 pt-2">
          <Button variant="outline" disabled={isPending} onClick={() => handleOpenChange(false)}>
            Cancel
          </Button>
          <Button
            type="submit"
            disabled={isPending || hasNewerServerVersion || taskMissingFromList}
          >
            {isEdit ? "Save changes" : "Create task"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
