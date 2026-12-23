import type { PagedTasksDto, TaskDto, TaskStatusCountsDto, WorkStatus } from "../../types/api";

interface PatchTaskOptions {
  onlyIfNewer: boolean;
}

interface PatchTaskResult {
  nextData: PagedTasksDto;
  found: boolean;
  changedFilterOrSortField: boolean;
  invalidRowVersion: boolean;
}

interface RemoveTaskResult {
  nextData: PagedTasksDto;
  found: boolean;
}

const FILTER_OR_SORT_KEYS: (keyof TaskDto)[] = [
  "status",
  "priority",
  "assigneeId",
  "dueDate",
  "title",
  "updatedAt"
];

// Decode Base64 to 8 bytes and compare unsigned byte-by-byte (SQL Server big-endian rowversion)
// Returns null when either value is missing or malformed so callers can reconcile instead of silently dropping
export function compareRowVersions(a: string, b: string): number | null {
  if (!a || !b) {
    return null;
  }

  let bytesA: string;
  let bytesB: string;
  try {
    bytesA = atob(a);
    bytesB = atob(b);
  } catch {
    return null;
  }

  if (bytesA.length !== 8 || bytesB.length !== 8) {
    return null;
  }

  for (let i = 0; i < 8; i += 1) {
    const valA = bytesA.charCodeAt(i);
    const valB = bytesB.charCodeAt(i);
    if (valA < valB) {
      return -1;
    }
    if (valA > valB) {
      return 1;
    }
  }

  return 0;
}

export function applyStatusDelta(
  counts: TaskStatusCountsDto,
  fromStatus: WorkStatus | null,
  toStatus: WorkStatus | null
): TaskStatusCountsDto {
  if (fromStatus === toStatus) {
    return counts;
  }

  const next: TaskStatusCountsDto = {
    toDo: counts.toDo,
    inProgress: counts.inProgress,
    done: counts.done
  };

  if (fromStatus === "ToDo") {
    next.toDo = Math.max(0, next.toDo - 1);
  } else if (fromStatus === "InProgress") {
    next.inProgress = Math.max(0, next.inProgress - 1);
  } else if (fromStatus === "Done") {
    next.done = Math.max(0, next.done - 1);
  }

  if (toStatus === "ToDo") {
    next.toDo += 1;
  } else if (toStatus === "InProgress") {
    next.inProgress += 1;
  } else if (toStatus === "Done") {
    next.done += 1;
  }

  return next;
}

export function patchTaskInPagedData(
  data: PagedTasksDto,
  incoming: TaskDto,
  options: PatchTaskOptions
): PatchTaskResult {
  let found = false;
  let changedFilterOrSortField = false;
  let invalidRowVersion = false;
  let oldStatus: WorkStatus | null = null;
  let appliedIncoming = false;

  const nextItems = data.items.map((row) => {
    if (row.id !== incoming.id) {
      return row;
    }

    found = true;
    if (options.onlyIfNewer) {
      const comparison = compareRowVersions(incoming.rowVersion, row.rowVersion);
      if (comparison === null) {
        invalidRowVersion = true;
        return row;
      }
      if (comparison <= 0) {
        return row;
      }
    }

    appliedIncoming = true;
    oldStatus = row.status;
    for (const key of FILTER_OR_SORT_KEYS) {
      if (row[key] !== incoming[key]) {
        changedFilterOrSortField = true;
        break;
      }
    }

    return incoming;
  });

  if (!found || !appliedIncoming) {
    return { nextData: data, found, changedFilterOrSortField: false, invalidRowVersion };
  }

  const nextCounts =
    oldStatus !== null
      ? applyStatusDelta(data.statusCounts, oldStatus, incoming.status)
      : data.statusCounts;

  return {
    nextData: {
      ...data,
      items: nextItems,
      statusCounts: nextCounts
    },
    found: true,
    changedFilterOrSortField,
    invalidRowVersion
  };
}

export function removeTaskFromPagedData(
  data: PagedTasksDto,
  taskId: string
): RemoveTaskResult {
  let removedStatus: WorkStatus | null = null;
  const nextItems: TaskDto[] = [];

  for (const row of data.items) {
    if (row.id === taskId) {
      removedStatus = row.status;
      continue;
    }
    nextItems.push(row);
  }

  if (removedStatus === null) {
    return { nextData: data, found: false };
  }

  return {
    nextData: {
      ...data,
      items: nextItems,
      totalCount: Math.max(0, data.totalCount - 1),
      statusCounts: applyStatusDelta(data.statusCounts, removedStatus, null)
    },
    found: true
  };
}
