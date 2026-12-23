import { useState, type ReactNode } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { safeDefaultRoute, TEAM_TASKS_ROUTE_PATTERN } from "../features/auth/AuthGuard";
import { CURRENT_USER_QUERY_KEY, useCurrentUser } from "../features/auth/useCurrentUser";
import { useAdmins } from "../features/super-admin/useAdmins";
import { useTeams } from "../features/teams/useTeams";
import { parseAdminIdParam, withAdminId } from "../lib/adminFilter";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../lib/apiClient";
import type { UserDto } from "../types/api";
import { SidebarNav } from "./SidebarNav";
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

  async function handleSignOut() {
    setIsSigningOut(true);
    setSignOutError(null);
    try {
      await queryClient.cancelQueries({ queryKey: CURRENT_USER_QUERY_KEY });
      await apiRequest<void>("/api/auth/logout", { method: "POST", skipAuthRedirect: true });
      try {
        await refreshCsrfToken();
      } catch {
        clearCsrfTokenCache();
      }
      clearAndGoToLogin();
    } catch (error) {
      const apiError = error as ApiError;
      if (apiError.status === 401) {
        clearCsrfTokenCache();
        clearAndGoToLogin();
        return;
      }
      setSignOutError("Could not sign out. Please try again.");
    } finally {
      setIsSigningOut(false);
    }
  }

  return (
    <div className="flex min-h-dvh flex-col bg-[var(--md-sys-color-surface)]">
      <header className="border-b border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] px-6 py-3">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <Link to={user ? safeDefaultRoute(user) : "/"} className="flex items-center gap-2">
            <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]" aria-hidden="true">
              checklist
            </span>
            <span className="font-[Space_Grotesk] text-lg font-medium text-[var(--md-sys-color-on-surface)]">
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
                <span className="text-sm text-[var(--md-sys-color-on-surface)]">{user.email}</span>
                <Badge variant="primary">{getRoleLabel(user)}</Badge>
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
