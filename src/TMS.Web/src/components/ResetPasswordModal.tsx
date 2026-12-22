import { useRef, useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { ADMINS_QUERY_KEY } from "../features/super-admin/useAdmins";
import { apiRequest, type ApiError } from "../lib/apiClient";
import type { AdminResetPasswordRequest } from "../types/api";
import { CredentialsCard } from "./CredentialsCard";
import { TempPasswordField } from "./TempPasswordField";
import { Button } from "./ui/button";
import { Dialog } from "./ui/dialog";

export interface ResetPasswordTarget {
  id: string;
  email: string;
}

export interface ResetPasswordModalProps {
  target: ResetPasswordTarget | null;
  onClose: () => void;
}

export function ResetPasswordModal({ target, onClose }: ResetPasswordModalProps) {
  const queryClient = useQueryClient();
  const requestIdRef = useRef(0);
  const [newPassword, setNewPassword] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [issuedCredentials, setIssuedCredentials] = useState<{ email: string; password: string } | null>(null);

  function handleClose() {
    requestIdRef.current += 1;
    setNewPassword("");
    setErrorMessage(null);
    setIssuedCredentials(null);
    onClose();
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!target || isSubmitting) {
      return;
    }

    setErrorMessage(null);
    if (newPassword.length === 0) {
      setErrorMessage("Please enter or generate a temporary password.");
      return;
    }

    const requestId = requestIdRef.current + 1;
    requestIdRef.current = requestId;
    const submittedEmail = target.email;
    const submittedPassword = newPassword;

    setIsSubmitting(true);
    try {
      const payload: AdminResetPasswordRequest = { newPassword: submittedPassword };
      await apiRequest<void>(`/api/users/${target.id}/reset-password`, {
        method: "POST",
        body: payload
      });
      await queryClient.invalidateQueries({ queryKey: ["users"] });
      await queryClient.invalidateQueries({ queryKey: ADMINS_QUERY_KEY });
      if (requestIdRef.current !== requestId) {
        return;
      }

      setIssuedCredentials({ email: submittedEmail, password: submittedPassword });
      setNewPassword("");
    } catch (error) {
      if (requestIdRef.current !== requestId) {
        return;
      }

      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not reset password.");
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <Dialog
      open={target !== null}
      onOpenChange={(open) => {
        if (!open && !isSubmitting) {
          handleClose();
        }
      }}
      title="Reset password"
      description={target ? `Set a new temporary password for ${target.email}.` : undefined}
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

          <TempPasswordField
            id="reset-temp-password"
            label="New temporary password"
            value={newPassword}
            onChange={setNewPassword}
            disabled={isSubmitting}
          />

          <div className="flex items-center justify-end gap-2">
            <Button variant="outline" onClick={handleClose} disabled={isSubmitting}>
              Cancel
            </Button>
            <Button type="submit" disabled={isSubmitting}>
              {isSubmitting ? "Resetting..." : "Reset password"}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
