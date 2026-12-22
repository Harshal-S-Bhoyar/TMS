import { Badge } from "../../components/ui/badge";
import { Button } from "../../components/ui/button";
import { useCurrentUser } from "../auth/useCurrentUser";
import { useTeams } from "./useTeams";

export function StandardWorkspace() {
  const { data: user } = useCurrentUser();
  const { data: teams, isPending, isError, refetch } = useTeams();

  const roleLabel = user?.isTeamLead ? "Team Lead" : "Member";

  return (
    <section className="flex flex-col gap-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
            My teams
          </h1>
          <p className="mt-1 text-sm text-[var(--md-sys-color-on-surface-variant)]">
            Task boards arrive in Phase 3.
          </p>
        </div>
        <Badge variant="primary">{roleLabel}</Badge>
      </div>

      {isPending && (
        <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Loading your teams...</p>
      )}

      {isError && (
        <div
          role="alert"
          className="flex items-center justify-between gap-3 rounded-xl bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
        >
          <span>Could not load your teams.</span>
          <Button variant="outline" size="sm" onClick={() => void refetch()}>
            Retry
          </Button>
        </div>
      )}

      {!isPending && !isError && teams && teams.length === 0 && (
        <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-6">
          <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">
            You are not assigned to any team yet.
          </p>
        </div>
      )}

      {!isPending && !isError && teams && teams.length > 0 && (
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {teams.map((team) => (
            <article
              key={team.id}
              className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-lowest)] p-5"
            >
              <h2 className="text-base font-medium text-[var(--md-sys-color-on-surface)]">{team.name}</h2>
              <dl className="mt-3 flex flex-col gap-1.5 text-sm text-[var(--md-sys-color-on-surface-variant)]">
                <div className="flex items-center justify-between gap-2">
                  <dt>Team Lead</dt>
                  <dd className="truncate font-medium text-[var(--md-sys-color-on-surface)]">
                    {team.leadEmail ?? "Unassigned"}
                  </dd>
                </div>
                <div className="flex items-center justify-between gap-2">
                  <dt>Members</dt>
                  <dd className="tabular-nums font-medium text-[var(--md-sys-color-on-surface)]">
                    {team.memberCount}
                  </dd>
                </div>
              </dl>
            </article>
          ))}
        </div>
      )}
    </section>
  );
}
