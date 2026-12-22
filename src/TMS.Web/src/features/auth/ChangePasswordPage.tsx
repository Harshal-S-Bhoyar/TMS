import { useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router-dom";
import { Button } from "../../components/ui/button";
import { Input } from "../../components/ui/input";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../../lib/apiClient";
import type { ChangePasswordRequest, UserDto } from "../../types/api";
import { safeDefaultRoute } from "./AuthGuard";
import { CURRENT_USER_QUERY_KEY } from "./useCurrentUser";

export function ChangePasswordPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const [currentPassword, setCurrentPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [passwordChanged, setPasswordChanged] = useState(false);
  const [refetchFailed, setRefetchFailed] = useState(false);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);

  async function refetchUserAndNavigate() {
    if (isRefreshing) {
      return;
    }

    setErrorMessage(null);
    setRefetchFailed(false);
    setIsRefreshing(true);
    try {
      // Fetch directly so a transient /me failure does not flip AuthGuard into its error screen
      const updatedUser = await apiRequest<UserDto>("/api/auth/me", {
        skipAuthRedirect: true
      });
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, updatedUser);
      navigate(safeDefaultRoute(updatedUser), { replace: true });
    } catch (error) {
      const apiError = error as ApiError;
      setRefetchFailed(true);
      if (apiError.status === 401) {
        setErrorMessage("Password updated, but your session expired. Please sign in again.");
      } else {
        setErrorMessage("Password updated, but we could not refresh your session. Please retry or sign in again.");
      }
    } finally {
      setIsRefreshing(false);
    }
  }

  function handleReturnToLogin() {
    clearCsrfTokenCache();
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
    navigate("/login", { replace: true });
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isSubmitting || passwordChanged) {
      return;
    }

    setErrorMessage(null);
    setRefetchFailed(false);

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
      setPasswordChanged(true);

      try {
        await refreshCsrfToken();
      } catch {
        clearCsrfTokenCache();
      }
      await refetchUserAndNavigate();
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not update password.");
    } finally {
      setIsSubmitting(false);
    }
  }

  const formDisabled = isSubmitting || passwordChanged;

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
            <p>{errorMessage}</p>
            {refetchFailed && (
              <div className="mt-3 flex items-center gap-3">
                <Button
                  variant="outline"
                  size="sm"
                  disabled={isRefreshing}
                  onClick={() => void refetchUserAndNavigate()}
                  className="border-[var(--md-sys-color-on-error-container)] text-[var(--md-sys-color-on-error-container)]"
                >
                  {isRefreshing ? "Retrying..." : "Retry"}
                </Button>
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={handleReturnToLogin}
                  className="px-2 text-[var(--md-sys-color-on-error-container)] underline"
                >
                  Sign in
                </Button>
              </div>
            )}
          </div>
        )}

        <form onSubmit={(event) => void handleSubmit(event)} className="flex flex-col gap-4">
          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Current password
            <Input
              type="password"
              name="currentPassword"
              autoComplete="current-password"
              value={currentPassword}
              onChange={(event) => setCurrentPassword(event.target.value)}
              disabled={formDisabled}
            />
          </label>

          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            New password
            <Input
              type="password"
              name="newPassword"
              autoComplete="new-password"
              value={newPassword}
              onChange={(event) => setNewPassword(event.target.value)}
              disabled={formDisabled}
            />
          </label>

          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Confirm new password
            <Input
              type="password"
              name="confirmPassword"
              autoComplete="new-password"
              value={confirmPassword}
              onChange={(event) => setConfirmPassword(event.target.value)}
              disabled={formDisabled}
            />
          </label>

          <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
            Use 8-128 characters with at least one uppercase letter, one lowercase letter, and one digit.
          </p>

          <Button type="submit" disabled={formDisabled} className="mt-2 py-2.5">
            {isSubmitting ? "Updating..." : "Update password"}
          </Button>
        </form>
      </section>
    </main>
  );
}
