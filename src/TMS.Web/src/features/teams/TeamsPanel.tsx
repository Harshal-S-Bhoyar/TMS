import { Link } from "react-router-dom";
import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { withAdminId } from "../../lib/adminFilter";
import type { TeamDto } from "../../types/api";

export interface TeamsPanelProps {
  teams: TeamDto[];
  isPending: boolean;
  isError: boolean;
  selectedTeamId: string | null;
  selectedAdminId?: string;
  onSelectTeam: (teamId: string) => void;
  onRetry: () => void;
  onCreateClick: () => void;
  onDeleteTeam?: (team: TeamDto) => void;
}

export function TeamsPanel({
  teams,
  isPending,
  isError,
  selectedTeamId,
  selectedAdminId,
  onSelectTeam,
  onRetry,
  onCreateClick,
  onDeleteTeam
}: TeamsPanelProps) {
  return (
    <div className="flex flex-col gap-3 rounded-2xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] p-4">
      <div className="flex items-center justify-between gap-2">
        <h2 className="text-base font-medium text-[var(--md-sys-color-on-surface)]">Teams</h2>
        <Button variant="tonal" size="sm" onClick={onCreateClick}>
          Create team
        </Button>
      </div>

      {isPending && (
        <p className="py-4 text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading teams...</p>
      )}

      {isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-2 rounded-lg bg-[var(--md-sys-color-error-container)] px-3 py-2 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load teams.</span>
          <Button variant="outline" size="sm" onClick={onRetry}>
            Retry
          </Button>
        </div>
      )}

      {!isPending && !isError && teams.length === 0 && (
        <p className="py-4 text-sm text-[var(--md-sys-color-on-surface-variant)]">
          No teams found. Create a team to start adding members.
        </p>
      )}

      {!isPending && !isError && teams.length > 0 && (
        <ul className="flex flex-col gap-2">
          {teams.map((team) => {
            const isSelected = team.id === selectedTeamId;
            return (
              <li key={team.id}>
                <button
                  type="button"
                  onClick={() => onSelectTeam(team.id)}
                  className={[
                    "flex min-h-11 w-full flex-col gap-1 rounded-xl p-3 text-left cursor-pointer focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]",
                    isSelected
                      ? "bg-[var(--md-sys-color-secondary-container)] text-[var(--md-sys-color-on-secondary-container)]"
                      : "bg-[var(--md-sys-color-surface-container-low)] text-[var(--md-sys-color-on-surface)] hover:bg-[var(--md-sys-color-surface-container-high)]"
                  ].join(" ")}
                >
                  <div className="flex items-center justify-between gap-2">
                    <span className="truncate font-medium">{team.name}</span>
                    <Badge variant={isSelected ? "secondary" : "neutral"} className="tabular-nums">
                      {team.memberCount}
                    </Badge>
                  </div>
                  <p className="truncate text-xs opacity-80">
                    Lead: {team.leadEmail ?? "Unassigned"}
                  </p>
                </button>
                <div className="mt-1 flex items-center justify-between gap-2 px-1">
                  <Link
                    to={withAdminId(`/teams/${team.id}/tasks`, selectedAdminId)}
                    className="inline-flex min-h-11 items-center gap-1.5 rounded-lg px-2 text-xs font-medium text-[var(--md-sys-color-primary)] hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--md-sys-color-primary)]"
                  >
                    <span className="material-symbols-rounded text-base" aria-hidden="true">task_alt</span>
                    View tasks
                  </Link>
                  {onDeleteTeam && (
                    <span title={team.memberCount > 0 ? "Remove all members before deleting this team." : undefined}>
                      <Button
                        variant="ghost"
                        size="sm"
                        disabled={team.memberCount > 0}
                        onClick={() => onDeleteTeam(team)}
                        className="text-[var(--md-sys-color-error)]"
                      >
                        Delete
                      </Button>
                    </span>
                  )}
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
