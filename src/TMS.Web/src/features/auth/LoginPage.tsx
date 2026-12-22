import { useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../../lib/apiClient";
import type { LoginRequest, UserDto } from "../../types/api";
import { CURRENT_USER_QUERY_KEY } from "./useCurrentUser";

interface LoginLocationState {
  resetSuccess?: boolean;
}

export function LoginPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();

  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  const locationState = location.state as LoginLocationState | null;
  const showResetNotice = locationState?.resetSuccess === true;

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setErrorMessage(null);

    if (email.trim().length === 0 || password.length === 0) {
      setErrorMessage("Please enter your email and password.");
      return;
    }

    setIsSubmitting(true);
    try {
      const payload: LoginRequest = { email, password };
      const user = await apiRequest<UserDto>("/api/auth/login", {
        method: "POST",
        body: payload,
        skipAuthRedirect: true
      });

      try {
        await refreshCsrfToken();
      } catch (csrfError) {
        console.error("Failed to refresh CSRF token after login", csrfError);
        clearCsrfTokenCache();
      }
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, user);

      if (user.mustChangePassword) {
        navigate("/change-password", { replace: true });
      } else {
        navigate("/", { replace: true });
      }
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Invalid email or password.");
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <main className="flex min-h-dvh items-center justify-center bg-[var(--md-sys-color-surface)] p-6">
      <section className="w-full max-w-md rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8">
        <div className="mb-6 flex items-center gap-3">
          <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]">checklist</span>
          <div>
            <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">Sign in to TMS</h1>
            <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Task Management System</p>
          </div>
        </div>

        {showResetNotice && (
          <div
            role="status"
            className="mb-4 rounded-lg bg-[var(--status-done-container)] px-4 py-3 text-sm text-[var(--status-on-done)]"
          >
            Password reset complete. Sign in with your new password.
          </div>
        )}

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
            Email
            <input
              type="email"
              name="email"
              autoComplete="email"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
              disabled={isSubmitting}
              className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
            />
          </label>

          <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
            Password
            <input
              type="password"
              name="password"
              autoComplete="current-password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              disabled={isSubmitting}
              className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
            />
          </label>

          <button
            type="submit"
            disabled={isSubmitting}
            className="mt-2 rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2.5 text-sm font-medium text-[var(--md-sys-color-on-primary)] disabled:opacity-60"
          >
            {isSubmitting ? "Signing in..." : "Sign in"}
          </button>
        </form>

        <div className="mt-5 text-center">
          <Link
            to="/forgot-password"
            className="text-sm font-medium text-[var(--md-sys-color-primary)] hover:underline"
          >
            Forgot password?
          </Link>
        </div>
      </section>
    </main>
  );
}
