import { useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useNavigate } from "react-router-dom";
import loginBanner from "../../../asset/login_banner.webp";
import { Button } from "../../components/ui/button";
import { Input } from "../../components/ui/input";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../../lib/apiClient";
import type { LoginRequest, UserDto } from "../../types/api";
import { safeDefaultRoute } from "./AuthGuard";
import { CURRENT_USER_QUERY_KEY } from "./useCurrentUser";

interface LoginLocationState {
  resetSuccess?: boolean;
}

function getLoginErrorMessage(error: unknown): string {
  if (!error || typeof error !== "object") {
    return "Unable to sign in right now. Please try again.";
  }

  const apiError = error as Partial<ApiError>;
  const title = typeof apiError.title === "string" ? apiError.title.trim() : "";
  if (title.length > 0) {
    return title;
  }
  if (apiError.status === 401) {
    return "Invalid email or password.";
  }
  if (apiError.status === 429) {
    return "Too many sign-in attempts. Please wait and try again.";
  }
  return "Unable to sign in right now. Please try again.";
}

export function LoginPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();

  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  const locationState = location.state as LoginLocationState | null;
  const showResetNotice = locationState?.resetSuccess === true;

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isSubmitting) {
      return;
    }

    setErrorMessage(null);
    if (email.trim().length === 0 || password.length === 0) {
      setErrorMessage("Please enter your email and password.");
      return;
    }

    setShowPassword(false);
    setIsSubmitting(true);
    try {
      const payload: LoginRequest = { email, password };
      const user = await apiRequest<UserDto>("/api/auth/login", {
        method: "POST",
        body: payload,
        skipAuthRedirect: true
      });
      if (!user || typeof user.role !== "string" || typeof user.mustChangePassword !== "boolean") {
        setErrorMessage("Unexpected response from server. Please try again.");
        return;
      }

      // Clear stale CSRF cache on refresh failure so the next mutation fetches a fresh token
      try {
        await refreshCsrfToken();
      } catch {
        clearCsrfTokenCache();
      }

      queryClient.clear();
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, user);
      navigate(user.mustChangePassword ? "/change-password" : safeDefaultRoute(user), { replace: true });
    } catch (error) {
      setErrorMessage(getLoginErrorMessage(error));
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <main className="grid min-h-dvh grid-cols-1 bg-[var(--md-sys-color-surface)] p-4 lg:grid-cols-2 lg:gap-6 lg:p-6">
      <section className="hidden flex-col justify-between gap-8 rounded-3xl bg-[var(--md-sys-color-primary-container)] p-10 lg:flex">
        <div>
          <p className="font-display text-5xl leading-tight font-medium text-balance text-[var(--md-sys-color-primary)]">
            Track
          </p>
          <p className="mt-1 text-xl text-pretty text-[var(--md-sys-color-on-primary-container)]">
            your team tasks in one workspace
          </p>
        </div>

        {/* Fixed white backdrop keeps login_banner.webp clean in light and dark themes */}
        <div className="flex flex-1 items-center justify-center rounded-2xl bg-white p-6">
          <img src={loginBanner} alt="Team managing tasks together" className="h-auto w-full max-w-lg object-contain" />
        </div>
      </section>

      <section className="flex flex-col items-center justify-center px-4 py-8 sm:px-8">
        <div className="w-full max-w-sm">
          <div className="mb-10 flex items-center justify-center gap-3">
            <div aria-hidden="true" className="flex size-9 flex-col justify-center gap-1 rounded-lg bg-[var(--md-sys-color-primary)] px-2">
              <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]" />
              <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]/30">
                <span className="block h-full w-2/3 rounded-full bg-[var(--md-sys-color-on-primary)]" />
              </span>
              <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]/30">
                <span className="block h-full w-1/3 rounded-full bg-[var(--md-sys-color-on-primary)]" />
              </span>
            </div>
            <span className="font-display text-2xl font-semibold text-[var(--md-sys-color-on-surface)]">TMS</span>
          </div>

          <h1 className="text-3xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">Sign in</h1>
          <p className="mt-1 text-sm text-pretty text-[var(--md-sys-color-on-surface-variant)]">Sign in to continue to your workspace</p>

          {showResetNotice && (
            <div role="status" className="mt-6 rounded-lg bg-[var(--status-done-container)] px-4 py-3 text-sm text-[var(--status-on-done)]">
              Password reset complete. Sign in with your new password.
            </div>
          )}

          {errorMessage && (
            <div role="alert" className="mt-6 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]">
              {errorMessage}
            </div>
          )}

          <form
            method="post"
            onSubmit={(event) => void handleSubmit(event)}
            className="mt-6 flex flex-col gap-4"
          >
            <div className="flex flex-col gap-1.5">
              <label htmlFor="login-email" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Email
              </label>
              <Input
                id="login-email"
                type="email"
                name="email"
                autoComplete="email"
                value={email}
                onChange={(event) => setEmail(event.target.value)}
                disabled={isSubmitting}
                className="h-11"
              />
            </div>

            <div className="flex flex-col gap-1.5">
              <label htmlFor="login-password" className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
                Password
              </label>
              <div className="relative">
                <Input
                  id="login-password"
                  type={showPassword ? "text" : "password"}
                  name="password"
                  autoComplete="current-password"
                  spellCheck={false}
                  autoCorrect="off"
                  autoCapitalize="none"
                  value={password}
                  onChange={(event) => setPassword(event.target.value)}
                  disabled={isSubmitting}
                  className="h-11 pr-12"
                />
                <button
                  type="button"
                  onClick={() => setShowPassword((prev) => !prev)}
                  disabled={isSubmitting}
                  aria-label={showPassword ? "Hide password" : "Show password"}
                  className="absolute inset-y-0 right-0 flex w-11 items-center justify-center rounded-r-lg text-[var(--md-sys-color-on-surface-variant)] transition-colors hover:text-[var(--md-sys-color-on-surface)] focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--md-sys-color-primary)] disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <span className="material-symbols-rounded" aria-hidden="true">
                    {showPassword ? "visibility_off" : "visibility"}
                  </span>
                </button>
              </div>
            </div>

            <Button type="submit" disabled={isSubmitting} className="mt-2 h-11 w-full">
              {isSubmitting ? "Signing in..." : "Sign in"}
            </Button>
          </form>

          <div className="mt-4 flex flex-col items-center gap-2 text-center">
            <Link
              to="/forgot-password"
              className="inline-flex min-h-11 items-center rounded px-3 text-sm font-medium text-[var(--md-sys-color-primary)] hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]"
            >
              Forgot password?
            </Link>
            <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
              Accounts are managed by your team admin
            </p>
          </div>
        </div>
      </section>
    </main>
  );
}
