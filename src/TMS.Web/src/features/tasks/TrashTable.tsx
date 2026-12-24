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
import type { DeletedTaskDto } from "../../types/api";
import { formatDateTime, formatStatusLabel, getPriorityVariant } from "./taskColumns";

interface TrashTableProps {
  items: DeletedTaskDto[];
  isPending: boolean;
  onRestore: (item: DeletedTaskDto) => void;
}

export function TrashTable({ items, isPending, onRestore }: TrashTableProps) {
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>Title</TableHead>
          <TableHead>Status</TableHead>
          <TableHead>Priority</TableHead>
          <TableHead>Former Assignee</TableHead>
          <TableHead>Deleted By</TableHead>
          <TableHead>Deleted At</TableHead>
          <TableHead className="text-right">Action</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {items.map((item) => (
          <TableRow key={item.id}>
            <TableCell className="font-medium">{item.title}</TableCell>
            <TableCell>
              <Badge variant="neutral">{formatStatusLabel(item.status)}</Badge>
            </TableCell>
            <TableCell>
              <Badge variant={getPriorityVariant(item.priority)}>{item.priority}</Badge>
            </TableCell>
            <TableCell>
              {item.assigneeEmail ? (
                <span className="flex flex-wrap items-center gap-1.5 text-sm">
                  <span>{item.assigneeEmail}</span>
                  {item.assigneeId !== null && !item.assigneeIsActive && (
                    <Badge variant="error">Inactive!</Badge>
                  )}
                </span>
              ) : (
                <span className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
                  Unassigned
                </span>
              )}
            </TableCell>
            <TableCell className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
              {item.deletedByEmail ?? "—"}
            </TableCell>
            <TableCell className="whitespace-nowrap text-sm tabular-nums text-[var(--md-sys-color-on-surface-variant)]">
              {formatDateTime(item.deletedAt)}
            </TableCell>
            <TableCell className="text-right">
              <Button
                variant="outline"
                size="sm"
                disabled={isPending}
                onClick={() => onRestore(item)}
              >
                Restore
              </Button>
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}
