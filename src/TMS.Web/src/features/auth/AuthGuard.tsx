import type { ReactNode } from "react";
import { Navigate, useLocation } from "react-router-dom";
import { useCurrentUser } from "./useCurrentUser";

interface AuthGuardProps {
  children: ReactNode;
}

export function AuthGuard({ children }: AuthGuardProps) {
  const location = useLocation();
  const pathname = location.pathname;
  const { data: user, isPending, isError, refetch } = useCurrentUser();

  const isForgotPassword = pathname === "/forgot-password";
  const isLogin = pathname === "/login";
  const isChangePassword = pathname === "/change-password";
  const isKnownRoute = isForgotPassword || isLogin || isChangePassword || pathname === "/";

  if (!isKnownRoute) {
    if (isPending || isError) {
      return <Navigate to="/" replace />;
    }

    if (user === null) {
      return <Navigate to="/login" replace />;
    }

    if (user.mustChangePassword) {
      return <Navigate to="/change-password" replace />;
    }

    return <Navigate to="/" replace />;
  }

  // Forgot Password remains reachable while loading, on error, unauthenticated, or forced-change
  if (isForgotPassword) {
    if (!isPending && !isError && user !== null && !user.mustChangePassword) {
      return <Navigate to="/" replace />;
    }

    return <>{children}</>;
  }

  if (isPending) {
    return (
      <main className="flex min-h-dvh items-center justify-center bg-[var(--md-sys-color-surface)] p-6">
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading account...</p>
      </main>
    );
  }

  if (isError) {
    return (
      <main className="flex min-h-dvh items-center justify-center bg-[var(--md-sys-color-surface)] p-6">
        <section className="w-full max-w-md rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
          <h1 className="mb-2 text-lg font-medium text-[var(--md-sys-color-on-surface)]">Unable to verify session</h1>
          <p className="mb-4 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            Something went wrong while checking your account.
          </p>
          <button
            type="button"
            onClick={() => void refetch()}
            className="rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2 text-sm font-medium text-[var(--md-sys-color-on-primary)]"
          >
            Retry
          </button>
        </section>
      </main>
    );
  }

  if (user === null) {
    if (isLogin) {
      return <>{children}</>;
    }

    return <Navigate to="/login" replace />;
  }

  if (user.mustChangePassword) {
    if (isChangePassword) {
      return <>{children}</>;
    }

    return <Navigate to="/change-password" replace />;
  }

  if (isLogin || isChangePassword) {
    return <Navigate to="/" replace />;
  }

  return <>{children}</>;
}
