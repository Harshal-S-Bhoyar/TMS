import type { ApiError } from "../../lib/apiClient";
import type { TaskDto, WorkStatus } from "../../types/api";
import { Select } from "../../components/ui/select";
import { useUpdateTaskStatus } from "./useTeamTasks";

const STATUS_OPTIONS: { value: WorkStatus; label: string }[] = [
  { value: "ToDo", label: "To Do" },
  { value: "InProgress", label: "In Progress" },
  { value: "Done", label: "Done" }
];

export interface StatusDropdownProps {
  teamId: string;
  task: TaskDto;
  currentUserId: string;
  onError: (message: string) => void;
}

function getStatusErrorMessage(error: ApiError): string {
  if (error.detail) {
    return error.detail;
  }
  if (error.title) {
    return error.title;
  }
  if (error.status === 403) {
    return "Only the assigned user can change this task's status.";
  }
  if (error.status === 409) {
    return "This task was updated by someone else. The list has been refreshed.";
  }
  return "Could not update task status.";
}

export function StatusDropdown({
  teamId,
  task,
  currentUserId,
  onError
}: StatusDropdownProps) {
  const mutation = useUpdateTaskStatus(teamId);
  const isAssignee = task.assigneeId === currentUserId;
  const isDisabled = !isAssignee || mutation.isPending;

  async function handleStatusChange(nextValue: string) {
    const nextStatus = nextValue as WorkStatus;
    if (nextStatus === task.status) {
      return;
    }

    try {
      await mutation.mutateAsync({
        taskId: task.id,
        payload: {
          status: nextStatus,
          rowVersion: task.rowVersion
        }
      });
    } catch (error) {
      onError(getStatusErrorMessage(error as ApiError));
    }
  }

  return (
    <div className="w-36">
      <Select
        ariaLabel={`Status for ${task.title}`}
        value={task.status}
        disabled={isDisabled}
        onValueChange={(value) => void handleStatusChange(value)}
        options={STATUS_OPTIONS}
      />
    </div>
  );
}
