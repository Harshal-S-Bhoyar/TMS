import { useState } from "react";
import { ConfirmDialog } from "../../components/ConfirmDialog";
import { ResetPasswordModal, type ResetPasswordTarget } from "../../components/ResetPasswordModal";
import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../../components/ui/table";
import type { AdminDto } from "../../types/api";
import { useReactivateUser } from "../teams/useUsers";
import { CreateAdminModal } from "./CreateAdminModal";
import { ReassignTeamModal } from "./ReassignTeamModal";
import { useAdmins, useDeactivateAdmin } from "./useAdmins";

export function AdminManagementPage() {
  const { data: admins, isPending, isError, refetch } = useAdmins();
  const [isCreateOpen, setIsCreateOpen] = useState(false);
  const [reassignSource, setReassignSource] = useState<AdminDto | null>(null);
  const [resetTarget, setResetTarget] = useState<ResetPasswordTarget | null>(null);
  const [deactivateTarget, setDeactivateTarget] = useState<AdminDto | null>(null);
  const [deactivateError, setDeactivateError] = useState<string | null>(null);
  const [reactivateTarget, setReactivateTarget] = useState<AdminDto | null>(null);
  const [reactivateError, setReactivateError] = useState<string | null>(null);
  const deactivateAdmin = useDeactivateAdmin();
  const reactivateUser = useReactivateUser();

  return (
    <section className="flex flex-col gap-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
            Admin accounts
          </h1>
          <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            Manage isolated Admin scopes, reassign orphaned teams, and issue temporary passwords.
          </p>
        </div>
        <Button onClick={() => setIsCreateOpen(true)}>
          <span className="material-symbols-rounded text-base" aria-hidden="true">person_add</span>
          Create Admin
        </Button>
      </div>

      {isPending && (
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading Admin accounts...</p>
      )}

      {isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-3 rounded-xl bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load Admin accounts.</span>
          <Button variant="outline" size="sm" onClick={() => void refetch()}>
            Retry
          </Button>
        </div>
      )}

      {!isPending && !isError && admins && admins.length === 0 && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
          <p className="mb-3 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            No Admin accounts exist yet.
          </p>
          <Button onClick={() => setIsCreateOpen(true)}>Create Admin</Button>
        </div>
      )}

      {!isPending && !isError && admins && admins.length > 0 && (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Email</TableHead>
              <TableHead>Status</TableHead>
              <TableHead className="text-right">Teams</TableHead>
              <TableHead className="text-right">Active users</TableHead>
              <TableHead className="text-right">Actions</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {admins.map((admin) => {
              const hasDependencies = admin.teamCount > 0 || admin.activeUserCount > 0;
              let deactivateTooltip: string | undefined;
              if (!admin.isActive) {
                deactivateTooltip = "Inactive user";
              } else if (hasDependencies) {
                deactivateTooltip = "Reassign all teams and deactivate all active users first.";
              }

              return (
                <TableRow key={admin.id}>
                  <TableCell className="font-medium">{admin.email}</TableCell>
                  <TableCell>
                    <Badge variant={admin.isActive ? "success" : "neutral"}>
                      {admin.isActive ? "Active" : "Inactive"}
                    </Badge>
                  </TableCell>
                  <TableCell className="text-right tabular-nums">{admin.teamCount}</TableCell>
                  <TableCell className="text-right tabular-nums">{admin.activeUserCount}</TableCell>
                  <TableCell>
                    <div className="flex items-center justify-end gap-2">
                      <Button
                        variant="outline"
                        size="sm"
                        disabled={admin.teamCount === 0}
                        onClick={() => setReassignSource(admin)}
                      >
                        Reassign team
                      </Button>
                      <span title={admin.isActive ? undefined : "Inactive user"}>
                        <Button
                          variant="outline"
                          size="sm"
                          disabled={!admin.isActive}
                          onClick={() => setResetTarget({ id: admin.id, email: admin.email })}
                        >
                          Reset password
                        </Button>
                      </span>
                      {admin.isActive ? (
                        <span title={deactivateTooltip}>
                          <Button
                            variant="danger"
                            size="sm"
                            disabled={hasDependencies}
                            onClick={() => {
                              setDeactivateError(null);
                              setDeactivateTarget(admin);
                            }}
                          >
                            Deactivate
                          </Button>
                        </span>
                      ) : (
                        <Button
                          variant="outline"
                          size="sm"
                          onClick={() => {
                            setReactivateError(null);
                            setReactivateTarget(admin);
                          }}
                        >
                          Reactivate
                        </Button>
                      )}
                    </div>
                  </TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
      )}

      <CreateAdminModal open={isCreateOpen} onOpenChange={setIsCreateOpen} />
      <ReassignTeamModal
        sourceAdmin={reassignSource}
        admins={admins ?? []}
        onClose={() => setReassignSource(null)}
      />
      <ResetPasswordModal target={resetTarget} onClose={() => setResetTarget(null)} />
      <ConfirmDialog
        open={deactivateTarget !== null}
        title="Deactivate Admin"
        description={
          deactivateTarget
            ? `Deactivate "${deactivateTarget.email}"? This immediately revokes their session.`
            : ""
        }
        confirmLabel="Deactivate"
        isPending={deactivateAdmin.isPending}
        errorMessage={deactivateError}
        onCancel={() => {
          setDeactivateError(null);
          setDeactivateTarget(null);
        }}
        onConfirm={() => {
          if (!deactivateTarget) {
            return;
          }
          setDeactivateError(null);
          deactivateAdmin.mutate(deactivateTarget.id, {
            onSuccess: () => setDeactivateTarget(null),
            onError: (error) => {
              setDeactivateError(error.detail ?? error.title ?? "Could not deactivate Admin.");
            }
          });
        }}
      />
      <ConfirmDialog
        open={reactivateTarget !== null}
        title="Reactivate Admin"
        description={
          reactivateTarget
            ? `Reactivate "${reactivateTarget.email}"? They will be able to sign in again with their previous password.`
            : ""
        }
        confirmLabel="Reactivate"
        confirmVariant="primary"
        isPending={reactivateUser.isPending}
        errorMessage={reactivateError}
        onCancel={() => {
          setReactivateError(null);
          setReactivateTarget(null);
        }}
        onConfirm={() => {
          if (!reactivateTarget) {
            return;
          }
          setReactivateError(null);
          reactivateUser.mutate(
            { userId: reactivateTarget.id },
            {
              onSuccess: () => setReactivateTarget(null),
              onError: (error) => {
                setReactivateError(error.detail ?? error.title ?? "Could not reactivate Admin.");
              }
            }
          );
        }}
      />
    </section>
  );
}
