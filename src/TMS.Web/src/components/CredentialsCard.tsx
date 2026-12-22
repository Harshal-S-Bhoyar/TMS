import { useState } from "react";
import { Button } from "./ui/button";

export interface CredentialsCardProps {
  email: string;
  password: string;
  onDone: () => void;
}

export function CredentialsCard({ email, password, onDone }: CredentialsCardProps) {
  const [copyState, setCopyState] = useState<"idle" | "copied" | "failed">("idle");

  async function handleCopy() {
    try {
      await navigator.clipboard.writeText(`Email: ${email}\nTemporary password: ${password}`);
      setCopyState("copied");
    } catch {
      setCopyState("failed");
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-4">
        <p className="mb-3 text-xs text-[var(--md-sys-color-on-surface-variant)]">
          Share these credentials now. The temporary password will not be shown again after closing.
        </p>
        <dl className="flex flex-col gap-2 text-sm">
          <div>
            <dt className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">Email</dt>
            <dd className="select-all font-medium text-[var(--md-sys-color-on-surface)]">{email}</dd>
          </div>
          <div>
            <dt className="text-xs font-medium text-[var(--md-sys-color-on-surface-variant)]">
              Temporary password
            </dt>
            <dd className="select-all break-all font-mono text-sm text-[var(--md-sys-color-on-surface)]">
              {password}
            </dd>
          </div>
        </dl>
      </div>

      {copyState === "copied" && (
        <p role="status" className="text-xs font-medium text-[var(--status-on-done)]">
          Copied to clipboard.
        </p>
      )}
      {copyState === "failed" && (
        <p role="alert" className="text-xs font-medium text-[var(--md-sys-color-error)]">
          Copy failed — select and copy manually.
        </p>
      )}

      <div className="flex items-center justify-end gap-2">
        <Button variant="outline" onClick={() => void handleCopy()}>
          <span className="material-symbols-rounded text-base" aria-hidden="true">content_copy</span>
          Copy credentials
        </Button>
        <Button onClick={onDone}>Done</Button>
      </div>
    </div>
  );
}
