export interface TmsLogoMarkProps {
  size?: "sm" | "md";
}

export function TmsLogoMark({ size = "sm" }: TmsLogoMarkProps) {
  const boxClass =
    size === "md"
      ? "flex size-9 shrink-0 flex-col justify-center gap-1 rounded-lg bg-[var(--md-sys-color-primary)] px-2"
      : "flex size-8 shrink-0 flex-col justify-center gap-1 rounded-lg bg-[var(--md-sys-color-primary)] px-1.5";

  return (
    <span aria-hidden="true" className={boxClass}>
      <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]" />
      <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]/30">
        <span className="block h-full w-2/3 rounded-full bg-[var(--md-sys-color-on-primary)]" />
      </span>
      <span className="h-1 w-full rounded-full bg-[var(--md-sys-color-on-primary)]/30">
        <span className="block h-full w-1/3 rounded-full bg-[var(--md-sys-color-on-primary)]" />
      </span>
    </span>
  );
}
