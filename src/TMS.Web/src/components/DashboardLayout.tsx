import { useState, type ReactNode } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { CURRENT_USER_QUERY_KEY, useCurrentUser } from "../features/auth/useCurrentUser";
import { safeDefaultRoute } from "../features/auth/AuthGuard";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../lib/apiClient";
import type { UserDto } from "../types/api";
import { Badge } from "./ui/badge";
import { Button } from "./ui/button";

interface NavItem {
  label: string;
  to: string;
  icon: string;
}

function getNavItems(user: UserDto): NavItem[] {
  if (user.role === "SuperAdmin") {
    return [
      { label: "Admins", to: "/super-admin", icon: "admin_panel_settings" },
      { label: "Teams & Users", to: "/teams", icon: "groups" }
    ];
  }

  if (user.role === "Admin") {
    return [{ label: "Teams & Users", to: "/admin", icon: "groups" }];
  }

  return [{ label: "Workspace", to: safeDefaultRoute(user), icon: "dashboard" }];
}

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
  const queryClient = useQueryClient();
  const { data: user } = useCurrentUser();
  const [isSigningOut, setIsSigningOut] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);

  const navItems = user ? getNavItems(user) : [];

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
        <div className="mx-auto flex max-w-7xl items-center justify-between gap-4">
          <div className="flex items-center gap-6">
            <Link to={user ? safeDefaultRoute(user) : "/"} className="flex items-center gap-2">
              <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]" aria-hidden="true">checklist</span>
              <span className="font-[Space_Grotesk] text-lg font-medium text-[var(--md-sys-color-on-surface)]">TMS</span>
            </Link>

            <nav aria-label="Primary" className="flex items-center gap-1">
              {navItems.map((item) => {
                const isActive =
                  location.pathname === item.to ||
                  (user?.role === "Admin" && item.to === "/admin" && location.pathname === "/teams");
                return (
                  <Link
                    key={item.to}
                    to={item.to}
                    className={[
                      "inline-flex items-center gap-2 rounded-full px-3 py-1.5 text-sm font-medium whitespace-nowrap",
                      isActive
                        ? "bg-[var(--md-sys-color-primary-container)] text-[var(--md-sys-color-on-primary-container)]"
                        : "text-[var(--md-sys-color-on-surface-variant)] hover:bg-[var(--md-sys-color-surface-container-high)]"
                    ].join(" ")}
                  >
                    <span className="material-symbols-rounded text-base" aria-hidden="true">{item.icon}</span>
                    {item.label}
                  </Link>
                );
              })}
            </nav>
          </div>

          <div className="flex items-center gap-3">
            {user && (
              <div className="hidden items-center gap-2 sm:flex">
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

      <main className="mx-auto w-full max-w-7xl flex-1 p-6">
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
  );
}
