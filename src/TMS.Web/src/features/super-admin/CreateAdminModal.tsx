import { useRef, useState, type FormEvent } from "react";
import { CredentialsCard } from "../../components/CredentialsCard";
import { TempPasswordField } from "../../components/TempPasswordField";
import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import { Input } from "../../components/ui/input";
import type { ApiError } from "../../lib/apiClient";
import { useCreateAdmin } from "./useAdmins";

export interface CreateAdminModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

export function CreateAdminModal({ open, onOpenChange }: CreateAdminModalProps) {
  const createAdmin = useCreateAdmin();
  const requestIdRef = useRef(0);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [issuedCredentials, setIssuedCredentials] = useState<{ email: string; password: string } | null>(null);

  function handleClose() {
    requestIdRef.current += 1;
    setEmail("");
    setPassword("");
    setErrorMessage(null);
    setIssuedCredentials(null);
    onOpenChange(false);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (createAdmin.isPending) {
      return;
    }

    setErrorMessage(null);

    if (email.trim().length === 0 || password.length === 0) {
      setErrorMessage("Please enter an email and temporary password.");
      return;
    }

    const requestId = requestIdRef.current + 1;
    requestIdRef.current = requestId;
    const submittedPassword = password;

    try {
      const created = await createAdmin.mutateAsync({ email: email.trim(), password: submittedPassword });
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
      setErrorMessage(apiError.title || "Could not create Admin account.");
    }
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen && !createAdmin.isPending) {
          handleClose();
        }
      }}
      title="Create Admin"
      description="Create a new isolated Admin scope with a temporary password."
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
            <label htmlFor="create-admin-email" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
              Email
            </label>
            <Input
              id="create-admin-email"
              type="email"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
              disabled={createAdmin.isPending}
              placeholder="admin@company.com"
            />
          </div>

          <TempPasswordField
            id="create-admin-password"
            value={password}
            onChange={setPassword}
            disabled={createAdmin.isPending}
          />

          <div className="flex items-center justify-end gap-2">
            <Button variant="outline" onClick={handleClose} disabled={createAdmin.isPending}>
              Cancel
            </Button>
            <Button type="submit" disabled={createAdmin.isPending}>
              {createAdmin.isPending ? "Creating..." : "Create Admin"}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
