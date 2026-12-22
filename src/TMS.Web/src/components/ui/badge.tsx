import type { HTMLAttributes } from "react";

export type BadgeVariant = "primary" | "neutral" | "success" | "warning" | "error" | "outline";

const VARIANT_CLASSES: Record<BadgeVariant, string> = {
  primary: "bg-[var(--md-sys-color-primary-container)] text-[var(--md-sys-color-on-primary-container)]",
  neutral: "bg-[var(--md-sys-color-surface-variant)] text-[var(--md-sys-color-on-surface-variant)]",
  success: "bg-[var(--status-done-container)] text-[var(--status-on-done)]",
  warning: "bg-[var(--status-inprogress-container)] text-[var(--status-on-inprogress)]",
  error: "bg-[var(--md-sys-color-error-container)] text-[var(--md-sys-color-on-error-container)]",
  outline: "border border-[var(--md-sys-color-outline-variant)] bg-transparent text-[var(--md-sys-color-on-surface-variant)]"
};

export interface BadgeProps extends HTMLAttributes<HTMLSpanElement> {
  variant?: BadgeVariant;
}

export function Badge({ variant = "neutral", className = "", ...props }: BadgeProps) {
  const classes = [
    "inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-xs font-medium whitespace-nowrap",
    VARIANT_CLASSES[variant],
    className
  ]
    .filter(Boolean)
    .join(" ");

  return <span className={classes} {...props} />;
}
