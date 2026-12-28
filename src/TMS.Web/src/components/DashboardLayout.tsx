import { useEffect, useRef, useState, type ReactNode } from "react";
import type { HubConnection } from "@microsoft/signalr";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { safeDefaultRoute, TEAM_TASKS_ROUTE_PATTERN } from "../features/auth/AuthGuard";
import { CURRENT_USER_QUERY_KEY, useCurrentUser } from "../features/auth/useCurrentUser";
import { useAdmins } from "../features/super-admin/useAdmins";
import { useTeams } from "../features/teams/useTeams";
import { parseAdminIdParam, withAdminId } from "../lib/adminFilter";
import { apiRequest, clearCsrfTokenCache, getCsrfToken, refreshCsrfToken, type ApiError } from "../lib/apiClient";
import { createTaskHubConnection, type SignalRConnectionState } from "../lib/signalr";
import type { UserDto } from "../types/api";
import { SidebarNav } from "./SidebarNav";
import { TmsLogoMark } from "./TmsLogoMark";
import { Badge } from "./ui/badge";
import { Button } from "./ui/button";
import { Select } from "./ui/select";

function getRoleLabel(user: UserDto): string {
  if (user.role === "SuperAdmin") {
    return "Super Admin";
  }
  if (user.role === "Admin") {
    return "Admin";
  }
  if (user.isTeamLead) {
    return "Team Lead";
  }
  return "Member";
}

export interface DashboardLayoutProps {
  children: ReactNode;
}

export function DashboardLayout({ children }: DashboardLayoutProps) {
  const navigate = useNavigate();
  const location = useLocation();
  const [searchParams, setSearchParams] = useSearchParams();
  const queryClient = useQueryClient();
  const { data: user } = useCurrentUser();
  const [isSigningOut, setIsSigningOut] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);
  const [connectionState, setConnectionState] = useState<SignalRConnectionState>("offline");
  const stopConnectionRef = useRef<(() => void) | null>(null);

  const shouldConnect = Boolean(user && !user.mustChangePassword);

  useEffect(() => {
    if (!shouldConnect) {
      setConnectionState("offline");
      return;
    }

    // Per-effect lifecycle prevents a replaced StrictMode/user-switch connection from mutating state
    const lifecycle = { active: true };
    let activeConnection: HubConnection | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;

    function stopCurrent() {
      lifecycle.active = false;
      if (retryTimer !== null) {
        clearTimeout(retryTimer);
        retryTimer = null;
      }
      if (activeConnection) {
        const toStop = activeConnection;
        activeConnection = null;
        void toStop.stop().catch((err) => {
          console.error("Failed to stop SignalR connection", err);
        });
      }
    }

    stopConnectionRef.current = stopCurrent;

    async function connect(attempt: number) {
      let csrfToken: string | undefined;
      try {
        csrfToken = await getCsrfToken();
      } catch (err) {
        console.error("Failed to fetch CSRF token for SignalR negotiate", err);
        if (lifecycle.active) {
          setConnectionState("offline");
        }
        return;
      }

      if (!lifecycle.active) {
        return;
      }

      let connection: HubConnection;
      try {
        connection = createTaskHubConnection({
          queryClient,
          onStateChange: setConnectionState,
          isActive: () => lifecycle.active,
          csrfToken
        });
      } catch (err) {
        console.error("Failed to build SignalR connection", err);
        setConnectionState("offline");
        return;
      }

      activeConnection = connection;
      try {
        await connection.start();
        if (lifecycle.active && connection.state === "Connected") {
          setConnectionState("live");
        }
      } catch (err) {
        if (!lifecycle.active) {
          return;
        }
        console.error("SignalR initial connection failed", err);
        setConnectionState("offline");
        if (attempt < 3) {
          const delayMs = Math.min(10000, 2000 * (attempt + 1));
          retryTimer = setTimeout(() => {
            if (lifecycle.active) {
              void connect(attempt + 1);
            }
          }, delayMs);
        }
      }
    }

    void connect(0);

    return () => {
      stopCurrent();
      if (stopConnectionRef.current === stopCurrent) {
        stopConnectionRef.current = null;
      }
    };
  }, [shouldConnect, user?.id, queryClient]);

  const isSuperAdmin = user?.role === "SuperAdmin";
  const selectedAdminId = isSuperAdmin ? parseAdminIdParam(searchParams) : undefined;
  const adminsQuery = useAdmins(Boolean(isSuperAdmin));
  const teamsQuery = useTeams(
    selectedAdminId,
    Boolean(user) && !user?.mustChangePassword
  );

  const adminFilterOptions = [
    { value: "all", label: "All Admins" },
    ...(adminsQuery.data ?? []).map((admin) => ({
      value: admin.id,
      label: admin.isActive ? admin.email : `${admin.email} (Inactive)`
    }))
  ];

  // Keep an unmatched ?adminId= visible so Radix Select never renders blank
  if (selectedAdminId && !adminFilterOptions.some((option) => option.value === selectedAdminId)) {
    const missingAdminLabel = adminsQuery.isError
      ? "Selected Admin (unavailable)"
      : "Selected Admin";
    adminFilterOptions.push({ value: selectedAdminId, label: missingAdminLabel });
  }

  function handleAdminFilterChange(nextValue: string) {
    const nextAdminId = nextValue === "all" ? undefined : nextValue;
    // Redirect off a team tasks URL when switching Admin so stale cross-Admin tasks are not shown
    if (TEAM_TASKS_ROUTE_PATTERN.test(location.pathname)) {
      navigate(withAdminId("/teams", nextAdminId));
      return;
    }

    const nextParams = new URLSearchParams(searchParams);
    if (nextAdminId) {
      nextParams.set("adminId", nextAdminId);
    } else {
      nextParams.delete("adminId");
    }
    setSearchParams(nextParams, { replace: true });
  }

  function clearAndGoToLogin() {
    queryClient.clear();
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
    navigate("/login", { replace: true });
  }

  function stopSignalRConnection() {
    stopConnectionRef.current?.();
    stopConnectionRef.current = null;
  }

  async function handleSignOut() {
    setIsSigningOut(true);
    setSignOutError(null);
    try {
      await queryClient.cancelQueries();
      await apiRequest<void>("/api/auth/logout", { method: "POST", skipAuthRedirect: true });
      stopSignalRConnection();
      try {
        await refreshCsrfToken();
      } catch {
        clearCsrfTokenCache();
      }
      clearAndGoToLogin();
    } catch (error) {
      const apiError = error as ApiError;
      if (apiError.status === 401) {
        stopSignalRConnection();
        clearCsrfTokenCache();
        clearAndGoToLogin();
        return;
      }
      setSignOutError("Could not sign out. Please try again.");
    } finally {
      setIsSigningOut(false);
    }
  }

  let syncBadgeVariant: "success" | "warning" | "neutral" = "neutral";
  let syncDotClass = "bg-[var(--status-todo-dot)]";
  let syncBadgeLabel = "Offline";
  if (connectionState === "live") {
    syncBadgeVariant = "success";
    syncDotClass = "bg-[var(--status-done-dot)]";
    syncBadgeLabel = "Live Sync";
  } else if (connectionState === "reconnecting") {
    syncBadgeVariant = "warning";
    syncDotClass = "bg-[var(--status-inprogress-dot)]";
    syncBadgeLabel = "Reconnecting";
  }

  return (
    <div className="flex min-h-dvh flex-col bg-[var(--md-sys-color-surface)]">
      <header className="border-b border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] px-6 py-3">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <Link to={user ? safeDefaultRoute(user) : "/"} className="flex min-h-11 items-center gap-2.5 rounded-lg px-1 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]">
            <TmsLogoMark size="sm" />
            <span className="font-display text-lg font-semibold text-[var(--md-sys-color-on-surface)]">
              TMS
            </span>
          </Link>

          <div className="flex flex-wrap items-center gap-3">
            {isSuperAdmin && (
              <div className="flex flex-wrap items-center gap-2">
                <div className="w-56">
                  <Select
                    id="topbar-admin-filter"
                    ariaLabel="Filter by Admin"
                    value={selectedAdminId ?? "all"}
                    onValueChange={handleAdminFilterChange}
                    options={adminFilterOptions}
                  />
                </div>
                {adminsQuery.isError && (
                  <div
                    role="alert"
                    className="flex items-center gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-2.5 py-1 text-xs text-[var(--md-sys-color-on-error-container)]"
                  >
                    <span>Could not load admins.</span>
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => void adminsQuery.refetch()}
                    >
                      Retry
                    </Button>
                  </div>
                )}
              </div>
            )}
            {user && (
              <div className="hidden items-center gap-3 sm:flex">
                <Badge variant={syncBadgeVariant}>
                  {/* unslop-anything-ignore status-dot */}
                  <span className={`size-2 shrink-0 rounded-full ${syncDotClass}`} aria-hidden="true" />
                  {syncBadgeLabel}
                </Badge>
                <span className="text-sm text-[var(--md-sys-color-on-surface)]">{user.email}</span>
                <Badge variant="secondary">{getRoleLabel(user)}</Badge>
              </div>
            )}
            <Button variant="outline" size="sm" disabled={isSigningOut} onClick={() => void handleSignOut()}>
              Sign Out
            </Button>
          </div>
        </div>
      </header>

      <div className="flex flex-1 flex-col md:flex-row">
        <SidebarNav
          user={user}
          teams={teamsQuery.data ?? []}
          teamsLoading={teamsQuery.isPending}
          teamsError={teamsQuery.isError}
          onRetryTeams={() => void teamsQuery.refetch()}
          selectedAdminId={selectedAdminId}
        />

        <main className="min-w-0 flex-1 p-6">
          {signOutError && (
            <div
              role="alert"
              className="mb-4 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
            >
              {signOutError}
            </div>
          )}
          {children}
        </main>
      </div>
    </div>
  );
}
