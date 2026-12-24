import type { ReactNode } from "react";
import { Navigate, useLocation } from "react-router-dom";
import type { UserDto } from "../../types/api";
import { useCurrentUser } from "./useCurrentUser";

const VALID_DEFAULT_ROUTES = ["/super-admin", "/admin", "/team-lead", "/member"];
export const TEAM_TASKS_ROUTE_PATTERN = /^\/teams\/[^/]+\/tasks$/;

export function safeDefaultRoute(user: UserDto): string {
  if (VALID_DEFAULT_ROUTES.includes(user.defaultRoute) && isRoleAllowedForPath(user, user.defaultRoute)) {
    return user.defaultRoute;
  }

  // Fallback derived from role + isTeamLead so malformed server routes never loop to /login
  if (user.role === "SuperAdmin") {
    return "/super-admin";
  }

  if (user.role === "Admin") {
    return "/admin";
  }

  if (user.isTeamLead) {
    return "/team-lead";
  }

  return "/member";
}

function isRoleAllowedForPath(user: UserDto, pathname: string): boolean {
  if (pathname === "/super-admin") {
    return user.role === "SuperAdmin";
  }

  if (pathname === "/admin") {
    return user.role === "Admin";
  }

  if (pathname === "/teams" || pathname === "/trash") {
    return user.role === "Admin" || user.role === "SuperAdmin";
  }

  if (TEAM_TASKS_ROUTE_PATTERN.test(pathname)) {
    return true;
  }

  if (pathname === "/team-lead") {
    return user.role === "Standard" && user.isTeamLead;
  }

  if (pathname === "/member") {
    return user.role === "Standard" && !user.isTeamLead;
  }

  return false;
}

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
  const isProtectedRoleRoute =
    pathname === "/super-admin" ||
    pathname === "/admin" ||
    pathname === "/teams" ||
    pathname === "/trash" ||
    TEAM_TASKS_ROUTE_PATTERN.test(pathname) ||
    pathname === "/team-lead" ||
    pathname === "/member";

  // Forgot Password remains reachable while loading, on error, unauthenticated, or forced-change
  if (isForgotPassword) {
    if (!isPending && !isError && user !== null && !user.mustChangePassword) {
      return <Navigate to={safeDefaultRoute(user)} replace />;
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
            className="rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2 text-sm font-medium text-[var(--md-sys-color-on-primary)] cursor-pointer"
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

  const targetRoute = safeDefaultRoute(user);

  if (!isProtectedRoleRoute) {
    if (pathname !== targetRoute) {
      return <Navigate to={targetRoute} replace />;
    }

    return <>{children}</>;
  }

  if (!isRoleAllowedForPath(user, pathname)) {
    if (pathname !== targetRoute) {
      return <Navigate to={targetRoute} replace />;
    }
  }

  return <>{children}</>;
}
