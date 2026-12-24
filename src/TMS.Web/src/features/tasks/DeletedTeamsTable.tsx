import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../../components/ui/table";
import type { DeletedTeamDto } from "../../types/api";
import { formatDateTime } from "./taskColumns";

export interface DeletedTeamsTableProps {
  items: DeletedTeamDto[];
  isPending: boolean;
  isError: boolean;
  isRestoring: boolean;
  onRetry: () => void;
  onRestore: (team: DeletedTeamDto) => void;
}

export function DeletedTeamsTable({
  items,
  isPending,
  isError,
  isRestoring,
  onRetry,
  onRestore
}: DeletedTeamsTableProps) {
  if (isPending) {
    return <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading deleted teams...</p>;
  }

  if (isError) {
    return (
      <div
        role="alert"
        className="flex items-center justify-between gap-3 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
      >
        <span>Could not load deleted teams.</span>
        <Button variant="outline" size="sm" onClick={onRetry}>
          Retry
        </Button>
      </div>
    );
  }

  if (items.length === 0) {
    return (
      <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8 text-center">
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">No deleted teams found.</p>
      </div>
    );
  }

  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>Team</TableHead>
          <TableHead>Owner Admin</TableHead>
          <TableHead>Deleted by</TableHead>
          <TableHead>Deleted at</TableHead>
          <TableHead className="text-right">Tasks</TableHead>
          <TableHead className="text-right">Actions</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {items.map((team) => (
          <TableRow key={team.id}>
            <TableCell className="font-medium">{team.name}</TableCell>
            <TableCell>
              <div className="flex items-center gap-2">
                <span className="text-[var(--md-sys-color-on-surface-variant)]">{team.adminEmail}</span>
                {!team.adminIsActive && <Badge variant="error">Inactive!</Badge>}
              </div>
            </TableCell>
            <TableCell className="text-[var(--md-sys-color-on-surface-variant)]">
              {team.deletedByEmail ?? "—"}
            </TableCell>
            <TableCell className="text-[var(--md-sys-color-on-surface-variant)] tabular-nums">
              {formatDateTime(team.deletedAt)}
            </TableCell>
            <TableCell className="text-right tabular-nums">{team.taskCount}</TableCell>
            <TableCell className="text-right">
              <Button variant="outline" size="sm" disabled={isRestoring} onClick={() => onRestore(team)}>
                Restore
              </Button>
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}
