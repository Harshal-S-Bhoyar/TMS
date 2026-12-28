import { Link, useLocation } from "react-router-dom";
import { withAdminId } from "../lib/adminFilter";
import type { TeamDto, UserDto } from "../types/api";
import { Button } from "./ui/button";

export interface SidebarNavProps {
  user: UserDto | null | undefined;
  teams: TeamDto[];
  teamsLoading: boolean;
  teamsError?: boolean;
  onRetryTeams?: () => void;
  selectedAdminId?: string;
}

function navLinkClass(isActive: boolean): string {
  // Brand kit: sidebar rows use 12dp radius (rounded-xl), 44dp height, and secondary-container active fill
  if (isActive) {
    return "flex min-h-11 items-center gap-3 rounded-xl px-3 text-sm font-medium bg-[var(--md-sys-color-secondary-container)] text-[var(--md-sys-color-on-secondary-container)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]";
  }

  return "flex min-h-11 items-center gap-3 rounded-xl px-3 text-sm font-medium text-[var(--md-sys-color-on-surface)] hover:bg-[var(--md-sys-color-surface-container-high)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]";
}

export function SidebarNav({
  user,
  teams,
  teamsLoading,
  teamsError = false,
  onRetryTeams,
  selectedAdminId
}: SidebarNavProps) {
  const location = useLocation();
  const isSuperAdmin = user?.role === "SuperAdmin";
  const isAdminOrSuperAdmin = isSuperAdmin || user?.role === "Admin";
  const scopedAdminId = isSuperAdmin ? selectedAdminId : undefined;

  const manageTarget = withAdminId(isSuperAdmin ? "/teams" : "/admin", scopedAdminId);
  const isManageActive =
    location.pathname === "/teams" ||
    (user?.role === "Admin" && location.pathname === "/admin");
  const isTrashActive = location.pathname === "/trash";
  const trashTarget = withAdminId("/trash", scopedAdminId);
  const isAdminsActive = location.pathname === "/super-admin";

  return (
    <aside
      aria-label="Sidebar navigation"
      className="flex w-full shrink-0 flex-col gap-5 border-b border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-4 md:w-64 md:border-b-0 md:border-r"
    >
      <section aria-label="Teams">
        <h2 className="mb-2 px-3 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
          Teams
        </h2>
        {teamsLoading && (
          <p className="px-3 text-xs text-[var(--md-sys-color-on-surface-variant)]">
            Loading teams...
          </p>
        )}
        {!teamsLoading && teamsError && (
          <div
            role="alert"
            className="mx-1 flex flex-col gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-xs text-[var(--md-sys-color-on-error-container)]"
          >
            <span>Could not load teams.</span>
            {onRetryTeams && (
              <Button variant="outline" size="sm" onClick={onRetryTeams}>
                Retry
              </Button>
            )}
          </div>
        )}
        {!teamsLoading && !teamsError && teams.length === 0 && (
          <p className="px-3 text-xs text-[var(--md-sys-color-on-surface-variant)]">
            No teams yet
          </p>
        )}
        {!teamsLoading && !teamsError && teams.length > 0 && (
          <ul className="flex flex-col gap-1">
            {teams.map((team) => {
              const teamPath = `/teams/${team.id}/tasks`;
              return (
                <li key={team.id}>
                  <Link
                    to={withAdminId(teamPath, scopedAdminId)}
                    className={navLinkClass(location.pathname === teamPath)}
                  >
                    <span className="material-symbols-rounded text-base" aria-hidden="true">
                      group
                    </span>
                    <span className="truncate">{team.name}</span>
                  </Link>
                </li>
              );
            })}
          </ul>
        )}
      </section>

      {isAdminOrSuperAdmin && (
        <section aria-label="Manage">
          <h2 className="mb-2 px-3 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            Manage
          </h2>
          <Link to={manageTarget} className={navLinkClass(isManageActive)}>
            <span className="material-symbols-rounded text-base" aria-hidden="true">
              groups
            </span>
            Teams &amp; Users
          </Link>
          <Link to={trashTarget} className={`mt-1 ${navLinkClass(isTrashActive)}`}>
            <span className="material-symbols-rounded text-base" aria-hidden="true">
              delete
            </span>
            Trash
          </Link>
        </section>
      )}

      {isSuperAdmin && (
        <section aria-label="System">
          <h2 className="mb-2 px-3 text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
            System
          </h2>
          <Link to="/super-admin" className={navLinkClass(isAdminsActive)}>
            <span className="material-symbols-rounded text-base" aria-hidden="true">
              admin_panel_settings
            </span>
            Admins
          </Link>
        </section>
      )}
    </aside>
  );
}
