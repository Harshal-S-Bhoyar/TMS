import { useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router-dom";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../../lib/apiClient";
import type { ChangePasswordRequest } from "../../types/api";
import { CURRENT_USER_QUERY_KEY } from "./useCurrentUser";

export function ChangePasswordPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const [currentPassword, setCurrentPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setErrorMessage(null);

    if (currentPassword.length === 0 || newPassword.length === 0 || confirmPassword.length === 0) {
      setErrorMessage("Please fill in all password fields.");
      return;
    }

    if (newPassword !== confirmPassword) {
      setErrorMessage("Passwords do not match.");
      return;
    }

    setIsSubmitting(true);
    try {
      const payload: ChangePasswordRequest = { currentPassword, newPassword };
      await apiRequest<void>("/api/auth/change-password", {
        method: "POST",
        body: payload
      });

      try {
        await refreshCsrfToken();
      } catch (csrfError) {
        console.error("Failed to refresh CSRF token after password change", csrfError);
        clearCsrfTokenCache();
      }
      await queryClient.refetchQueries(
        { queryKey: CURRENT_USER_QUERY_KEY },
        { throwOnError: true }
      );
      navigate("/", { replace: true });
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not update password.");
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <main className="flex min-h-dvh items-center justify-center bg-[var(--md-sys-color-surface)] p-6">
      <section className="w-full max-w-md rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8">
        <div className="mb-6 flex items-center gap-3">
          <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]">lock_reset</span>
          <div>
            <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
              Change password
            </h1>
            <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
              Set a new password before continuing to TMS.
            </p>
          </div>
        </div>

        {errorMessage && (
          <div
            role="alert"
            className="mb-4 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            {errorMessage}
          </div>
        )}

        <form onSubmit={(event) => void handleSubmit(event)} className="flex flex-col gap-4">
          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Current password
            <input
              type="password"
              name="currentPassword"
              autoComplete="current-password"
              value={currentPassword}
              onChange={(event) => setCurrentPassword(event.target.value)}
              disabled={isSubmitting}
              className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
            />
          </label>

          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            New password
            <input
              type="password"
              name="newPassword"
              autoComplete="new-password"
              value={newPassword}
              onChange={(event) => setNewPassword(event.target.value)}
              disabled={isSubmitting}
              className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
            />
          </label>

          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Confirm new password
            <input
              type="password"
              name="confirmPassword"
              autoComplete="new-password"
              value={confirmPassword}
              onChange={(event) => setConfirmPassword(event.target.value)}
              disabled={isSubmitting}
              className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
            />
          </label>

          <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
            Use 8-128 characters with at least one uppercase letter, one lowercase letter, and one digit.
          </p>

          <button
            type="submit"
            disabled={isSubmitting}
            className="mt-2 rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2.5 text-sm font-medium text-[var(--md-sys-color-on-primary)] disabled:opacity-60"
          >
            {isSubmitting ? "Updating..." : "Update password"}
          </button>
        </form>
      </section>
    </main>
  );
}
