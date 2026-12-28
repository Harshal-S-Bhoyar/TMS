import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../../components/ui/table";
import type { ManagedUserDto } from "../../types/api";

export interface UsersDirectoryPanelProps {
  users: ManagedUserDto[];
  isPending: boolean;
  isError: boolean;
  showAdminColumn: boolean;
  onRetry: () => void;
  onCreateClick: () => void;
  onResetPassword: (user: ManagedUserDto) => void;
  onDeactivate: (user: ManagedUserDto) => void;
  onReactivate?: (user: ManagedUserDto) => void;
  canReactivateOrphan?: boolean;
  onReassign?: (user: ManagedUserDto) => void;
}

export function UsersDirectoryPanel({
  users,
  isPending,
  isError,
  showAdminColumn,
  onRetry,
  onCreateClick,
  onResetPassword,
  onDeactivate,
  onReactivate,
  canReactivateOrphan = false,
  onReassign
}: UsersDirectoryPanelProps) {
  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between gap-3">
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
          Includes active and inactive Standard users, including users not yet assigned to a team.
        </p>
        <Button size="sm" onClick={onCreateClick}>
          Create user
        </Button>
      </div>

      {isPending && (
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading users...</p>
      )}

      {isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-2 rounded-xl bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load users.</span>
          <Button variant="outline" size="sm" onClick={onRetry}>
            Retry
          </Button>
        </div>
      )}

      {!isPending && !isError && users.length === 0 && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">No Standard users found.</p>
        </div>
      )}

      {!isPending && !isError && users.length > 0 && (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Email</TableHead>
              {showAdminColumn && <TableHead>Admin</TableHead>}
              <TableHead>Status</TableHead>
              <TableHead>Team Lead</TableHead>
              <TableHead>Password change</TableHead>
              <TableHead className="text-right">Actions</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {users.map((user) => (
              <TableRow key={user.id}>
                <TableCell className="font-medium">{user.email}</TableCell>
                {showAdminColumn && (
                  <TableCell className="text-[var(--md-sys-color-on-surface-variant)]">
                    {user.adminEmail}
                  </TableCell>
                )}
                <TableCell>
                  <Badge variant={user.isActive ? "success" : "neutral"}>
                    {user.isActive ? "Active" : "Inactive"}
                  </Badge>
                </TableCell>
                <TableCell>
                  <Badge variant={user.isTeamLead ? "secondary" : "outline"}>
                    {user.isTeamLead ? "Team Lead" : "Member"}
                  </Badge>
                </TableCell>
                <TableCell>
                  <Badge variant={user.mustChangePassword ? "warning" : "outline"}>
                    {user.mustChangePassword ? "Required" : "Complete"}
                  </Badge>
                </TableCell>
                <TableCell className="text-right">
                  <div className="flex items-center justify-end gap-2">
                    {onReassign && (
                      <span title={user.isActive ? undefined : "Inactive user"}>
                        <Button
                          variant="outline"
                          size="sm"
                          disabled={!user.isActive}
                          onClick={() => onReassign(user)}
                        >
                          Reassign
                        </Button>
                      </span>
                    )}
                    <span title={user.isActive ? undefined : "Inactive user"}>
                      <Button
                        variant="outline"
                        size="sm"
                        disabled={!user.isActive}
                        onClick={() => onResetPassword(user)}
                      >
                        Reset password
                      </Button>
                    </span>
                    {user.isActive ? (
                      <Button
                        variant="outline-danger"
                        size="sm"
                        onClick={() => onDeactivate(user)}
                      >
                        Deactivate
                      </Button>
                    ) : (
                      onReactivate && (
                        <span
                          title={
                            !user.adminIsActive && !canReactivateOrphan
                              ? "Owner Admin is inactive"
                              : undefined
                          }
                        >
                          <Button
                            variant="outline"
                            size="sm"
                            disabled={!user.adminIsActive && !canReactivateOrphan}
                            onClick={() => onReactivate(user)}
                          >
                            Reactivate
                          </Button>
                        </span>
                      )
                    )}
                  </div>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
    </div>
  );
}
