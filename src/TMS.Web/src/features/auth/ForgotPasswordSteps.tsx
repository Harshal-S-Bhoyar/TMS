import type { FormEvent } from "react";

interface ForgotEmailStepProps {
  email: string;
  isSubmitting: boolean;
  onEmailChange: (value: string) => void;
  onSubmit: (event: FormEvent<HTMLFormElement>) => void;
}

export function ForgotEmailStep({
  email,
  isSubmitting,
  onEmailChange,
  onSubmit
}: ForgotEmailStepProps) {
  return (
    <form onSubmit={onSubmit} className="flex flex-col gap-4">
      <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        Email
        <input
          type="email"
          name="email"
          autoComplete="email"
          value={email}
          onChange={(event) => onEmailChange(event.target.value)}
          disabled={isSubmitting}
          className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
        />
      </label>
      <button
        type="submit"
        disabled={isSubmitting}
        className="mt-2 rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2.5 text-sm font-medium text-[var(--md-sys-color-on-primary)] disabled:opacity-60"
      >
        {isSubmitting ? "Sending..." : "Send code"}
      </button>
    </form>
  );
}

interface ForgotOtpStepProps {
  otp: string;
  cooldown: number;
  isSubmitting: boolean;
  onOtpChange: (value: string) => void;
  onSubmit: (event: FormEvent<HTMLFormElement>) => void;
  onResend: () => void;
  onChangeEmail: () => void;
}

export function ForgotOtpStep({
  otp,
  cooldown,
  isSubmitting,
  onOtpChange,
  onSubmit,
  onResend,
  onChangeEmail
}: ForgotOtpStepProps) {
  return (
    <form onSubmit={onSubmit} className="flex flex-col gap-4">
      <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        6-digit verification code
        <input
          type="text"
          name="otp"
          inputMode="numeric"
          autoComplete="one-time-code"
          maxLength={6}
          value={otp}
          onChange={(event) => onOtpChange(event.target.value)}
          disabled={isSubmitting}
          className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm tabular-nums text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
        />
      </label>
      <button
        type="submit"
        disabled={isSubmitting}
        className="rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2.5 text-sm font-medium text-[var(--md-sys-color-on-primary)] disabled:opacity-60"
      >
        {isSubmitting ? "Verifying..." : "Verify code"}
      </button>
      <div className="flex flex-col items-center gap-1">
        <button
          type="button"
          onClick={onResend}
          disabled={cooldown > 0 || isSubmitting}
          className="text-sm font-medium text-[var(--md-sys-color-primary)] disabled:opacity-50"
        >
          Resend code
        </button>
        {cooldown > 0 && (
          <p className="text-xs tabular-nums text-[var(--md-sys-color-on-surface-variant)]">
            You can request a new code in {cooldown}s.
          </p>
        )}
        <button
          type="button"
          onClick={onChangeEmail}
          disabled={isSubmitting}
          className="text-sm font-medium text-[var(--md-sys-color-on-surface-variant)] hover:underline disabled:opacity-50"
        >
          Change email
        </button>
      </div>
    </form>
  );
}

interface ForgotResetStepProps {
  newPassword: string;
  confirmPassword: string;
  isSubmitting: boolean;
  isTokenExpired: boolean;
  onNewPasswordChange: (value: string) => void;
  onConfirmPasswordChange: (value: string) => void;
  onSubmit: (event: FormEvent<HTMLFormElement>) => void;
  onRestart: () => void;
}

export function ForgotResetStep({
  newPassword,
  confirmPassword,
  isSubmitting,
  isTokenExpired,
  onNewPasswordChange,
  onConfirmPasswordChange,
  onSubmit,
  onRestart
}: ForgotResetStepProps) {
  return (
    <form onSubmit={onSubmit} className="flex flex-col gap-4">
      <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        New password
        <input
          type="password"
          name="newPassword"
          autoComplete="new-password"
          value={newPassword}
          onChange={(event) => onNewPasswordChange(event.target.value)}
          disabled={isSubmitting}
          className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
        />
      </label>
      <label className="flex flex-col gap-1 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        Confirm new password
        <input
          type="password"
          name="confirmPassword"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={(event) => onConfirmPasswordChange(event.target.value)}
          disabled={isSubmitting}
          className="rounded-lg border border-[var(--md-sys-color-outline)] bg-[var(--md-sys-color-surface-container-lowest)] px-3 py-2 text-sm text-[var(--md-sys-color-on-surface)] focus:border-[var(--md-sys-color-primary)] focus:outline-none"
        />
      </label>
      <button
        type="submit"
        disabled={isSubmitting}
        className="rounded-full bg-[var(--md-sys-color-primary)] px-5 py-2.5 text-sm font-medium text-[var(--md-sys-color-on-primary)] disabled:opacity-60"
      >
        {isSubmitting ? "Resetting..." : "Reset password"}
      </button>
      {isTokenExpired && (
        <button
          type="button"
          onClick={onRestart}
          className="text-sm font-medium text-[var(--md-sys-color-primary)] hover:underline"
        >
          Request a new code
        </button>
      )}
    </form>
  );
}
