import type { HTMLAttributes } from "react";
import type { TaskPriority, WorkStatus } from "../../types/api";

export type BadgeVariant =
  | "primary"
  | "secondary"
  | "neutral"
  | "success"
  | "warning"
  | "error"
  | "outline";

const VARIANT_CLASSES: Record<BadgeVariant, string> = {
  primary: "bg-[var(--md-sys-color-primary-container)] text-[var(--md-sys-color-on-primary-container)]",
  secondary: "bg-[var(--md-sys-color-secondary-container)] text-[var(--md-sys-color-on-secondary-container)]",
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
    "inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1 text-xs font-medium whitespace-nowrap",
    VARIANT_CLASSES[variant],
    className
  ]
    .filter(Boolean)
    .join(" ");

  return <span className={classes} {...props} />;
}

export interface StatusChipProps {
  status: WorkStatus;
  label?: string;
}

export function StatusChip({ status, label }: StatusChipProps) {
  let containerClass = "bg-[var(--status-todo-container)] text-[var(--status-on-todo)]";
  let dotClass = "bg-[var(--status-todo-dot)]";
  let defaultLabel = "To Do";

  if (status === "InProgress") {
    containerClass = "bg-[var(--status-inprogress-container)] text-[var(--status-on-inprogress)]";
    dotClass = "bg-[var(--status-inprogress-dot)]";
    defaultLabel = "In Progress";
  } else if (status === "Done") {
    containerClass = "bg-[var(--status-done-container)] text-[var(--status-on-done)]";
    dotClass = "bg-[var(--status-done-dot)]";
    defaultLabel = "Done";
  }

  return (
    <span
      className={`inline-flex h-8 items-center gap-2 rounded-lg px-3 text-xs font-medium whitespace-nowrap ${containerClass}`}
    >
      {/* unslop-anything-ignore status-dot */}
      <span className={`size-2 shrink-0 rounded-full ${dotClass}`} aria-hidden="true" />
      {label ?? defaultLabel}
    </span>
  );
}

export interface PriorityChipProps {
  priority: TaskPriority;
}

export function PriorityChip({ priority }: PriorityChipProps) {
  // Brand kit: High is filled red; Medium is outlined teal (avoids amber collision with In Progress); Low is outlined neutral
  let chipClass =
    "border border-[var(--priority-low-border)] bg-[var(--priority-low-container)] text-[var(--priority-on-low)]";

  if (priority === "High") {
    chipClass =
      "border border-[var(--priority-high-border)] bg-[var(--priority-high-container)] text-[var(--priority-on-high)]";
  } else if (priority === "Medium") {
    chipClass =
      "border border-[var(--priority-medium-border)] bg-[var(--priority-medium-container)] text-[var(--priority-on-medium)]";
  }

  return (
    <span
      className={`inline-flex h-8 items-center gap-1.5 rounded-lg px-2.5 text-xs font-medium whitespace-nowrap ${chipClass}`}
    >
      <span className="material-symbols-rounded text-base" aria-hidden="true">
        flag
      </span>
      {priority}
    </span>
  );
}
