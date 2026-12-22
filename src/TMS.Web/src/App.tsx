import { useEffect, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Route, Routes, useNavigate } from "react-router-dom";
import { AuthGuard } from "./features/auth/AuthGuard";
import { ChangePasswordPage } from "./features/auth/ChangePasswordPage";
import { ForgotPasswordPage } from "./features/auth/ForgotPasswordPage";
import { LoginPage } from "./features/auth/LoginPage";
import { CURRENT_USER_QUERY_KEY, useCurrentUser } from "./features/auth/useCurrentUser";
import {
  apiRequest,
  clearCsrfTokenCache,
  refreshCsrfToken,
  resetApiHandlers,
  setRedirectHandler,
  setUnauthorizedHandler
} from "./lib/apiClient";

function RouterBridge() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  useEffect(() => {
    setRedirectHandler((path) => navigate(path, { replace: true }));
    setUnauthorizedHandler(() => {
      queryClient.clear();
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
    });

    return () => {
      resetApiHandlers();
    };
  }, [navigate, queryClient]);

  return null;
}

function HomeShell() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { data: user } = useCurrentUser();
  const [isSigningOut, setIsSigningOut] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);

  async function handleSignOut() {
    setIsSigningOut(true);
    setSignOutError(null);
    try {
      await queryClient.cancelQueries({ queryKey: CURRENT_USER_QUERY_KEY });
      await apiRequest<void>("/api/auth/logout", {
        method: "POST",
        skipAuthRedirect: true
      });
      queryClient.clear();
      try {
        await refreshCsrfToken();
      } catch (csrfError) {
        console.error("Failed to refresh CSRF token after sign-out", csrfError);
        clearCsrfTokenCache();
      }
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
      navigate("/login", { replace: true });
    } catch (error) {
      console.error("Sign-out failed", error);
      setSignOutError("Could not sign out. Please try again.");
    } finally {
      setIsSigningOut(false);
    }
  }

  return (
    <main className="min-h-dvh bg-[var(--md-sys-color-surface)] p-8">
      <header className="mb-6 flex items-center justify-between border-b border-[var(--md-sys-color-outline-variant)] pb-4">
        <div className="flex items-center gap-3">
          <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]">checklist</span>
          <h1 className="text-2xl font-medium text-[var(--md-sys-color-on-surface)]">TMS</h1>
        </div>
        <div className="flex items-center gap-4">
          {user && (
            <div className="text-right">
              <p className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">{user.email}</p>
              <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">{user.role}</p>
            </div>
          )}
          <button
            type="button"
            disabled={isSigningOut}
            onClick={() => void handleSignOut()}
            className="rounded-full border border-[var(--md-sys-color-outline)] px-4 py-2 text-sm font-medium text-[var(--md-sys-color-on-surface)] disabled:opacity-60"
          >
            Sign Out
          </button>
        </div>
      </header>

      {signOutError && (
        <div
          role="alert"
          className="mb-4 max-w-xl rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          {signOutError}
        </div>
      )}

      <section className="max-w-xl rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
        <h2 className="mb-2 text-lg font-medium text-[var(--md-sys-color-on-surface)]">Workspace Ready</h2>
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
          You are signed in. Team and task management views are coming in Phase 2 and Phase 3.
        </p>
      </section>
    </main>
  );
}

export function App() {
  return (
    <>
      <RouterBridge />
      <Routes>
        <Route
          path="/login"
          element={
            <AuthGuard>
              <LoginPage />
            </AuthGuard>
          }
        />
        <Route
          path="/forgot-password"
          element={
            <AuthGuard>
              <ForgotPasswordPage />
            </AuthGuard>
          }
        />
        <Route
          path="/change-password"
          element={
            <AuthGuard>
              <ChangePasswordPage />
            </AuthGuard>
          }
        />
        <Route
          path="/"
          element={
            <AuthGuard>
              <HomeShell />
            </AuthGuard>
          }
        />
        <Route
          path="*"
          element={
            <AuthGuard>
              <HomeShell />
            </AuthGuard>
          }
        />
      </Routes>
    </>
  );
}
