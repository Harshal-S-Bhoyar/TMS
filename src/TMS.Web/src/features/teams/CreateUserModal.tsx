import { useRef, useState, type FormEvent } from "react";
import { CredentialsCard } from "../../components/CredentialsCard";
import { TempPasswordField } from "../../components/TempPasswordField";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Input } from "../../components/ui/input";
import { Select } from "../../components/ui/select";
import type { ApiError } from "../../lib/apiClient";
import type { AdminDto } from "../../types/api";
import { useCreateUser } from "./useUsers";

export interface CreateUserModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  isSuperAdmin: boolean;
  admins: AdminDto[];
  defaultAdminId?: string;
}

export function CreateUserModal({
  open,
  onOpenChange,
  isSuperAdmin,
  admins,
  defaultAdminId
}: CreateUserModalProps) {
  const createUser = useCreateUser();
  const requestIdRef = useRef(0);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [adminId, setAdminId] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [issuedCredentials, setIssuedCredentials] = useState<{ email: string; password: string } | null>(null);

  const activeAdminOptions = admins
    .filter((admin) => admin.isActive)
    .map((admin) => ({ value: admin.id, label: admin.email }));

  function handleClose() {
    requestIdRef.current += 1;
    setEmail("");
    setPassword("");
    setAdminId("");
    setErrorMessage(null);
    setIssuedCredentials(null);
    onOpenChange(false);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (createUser.isPending) {
      return;
    }

    setErrorMessage(null);

    if (email.trim().length === 0 || password.length === 0) {
      setErrorMessage("Please enter an email and temporary password.");
      return;
    }

    const effectiveAdminId = isSuperAdmin ? adminId || defaultAdminId || "" : undefined;
    if (isSuperAdmin && !effectiveAdminId) {
      setErrorMessage("Please select an Admin owner.");
      return;
    }

    const requestId = requestIdRef.current + 1;
    requestIdRef.current = requestId;
    const submittedPassword = password;

    try {
      const created = await createUser.mutateAsync({
        email: email.trim(),
        password: submittedPassword,
        adminId: effectiveAdminId
      });
      if (requestIdRef.current !== requestId) {
        return;
      }

      setIssuedCredentials({ email: created.email, password: submittedPassword });
      setPassword("");
    } catch (error) {
      if (requestIdRef.current !== requestId) {
        return;
      }

      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not create user.");
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !createUser.isPending) {
          handleClose();
        }
      }}
      title="Create user"
      description="Create a Standard user with a temporary password."
    >
      {issuedCredentials ? (
        <CredentialsCard
          email={issuedCredentials.email}
          password={issuedCredentials.password}
          onDone={handleClose}
        />
      ) : (
        <form onSubmit={(event) => void handleSubmit(event)} className="flex flex-col gap-4">
          {errorMessage && (
            <div
              role="alert"
              className="rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
            >
              {errorMessage}
            </div>
          )}

          <div className="flex flex-col gap-1.5">
            <label htmlFor="create-user-email" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Email
            </label>
            <Input
              id="create-user-email"
              type="email"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
              disabled={createUser.isPending}
              placeholder="member@company.com"
            />
          </div>

          {isSuperAdmin && (
            <div className="flex flex-col gap-1.5">
              <label htmlFor="create-user-admin" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Owning Admin
              </label>
              <Select
                id="create-user-admin"
                ariaLabel="Owning Admin"
                value={adminId || defaultAdminId || ""}
                onValueChange={setAdminId}
                options={activeAdminOptions}
                placeholder="Select active Admin"
                disabled={createUser.isPending || activeAdminOptions.length === 0}
              />
              {activeAdminOptions.length === 0 && (
                <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
                  No active Admins available.
                </p>
              )}
            </div>
          )}

          <TempPasswordField
            id="create-user-password"
            value={password}
            onChange={setPassword}
            disabled={createUser.isPending}
          />

          <div className="flex items-center justify-end gap-2">
            <Button variant="outline" onClick={handleClose} disabled={createUser.isPending}>
              Cancel
            </Button>
            <Button type="submit" disabled={createUser.isPending}>
              {createUser.isPending ? "Creating..." : "Create user"}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
