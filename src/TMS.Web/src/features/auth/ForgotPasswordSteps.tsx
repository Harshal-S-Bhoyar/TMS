import type { FormEvent } from "react";
import { Button } from "../../components/ui/button";
import { Input } from "../../components/ui/input";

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
      <label className="flex flex-col gap-1.5 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        Email
        <Input
          type="email"
          name="email"
          autoComplete="email"
          value={email}
          onChange={(event) => onEmailChange(event.target.value)}
          disabled={isSubmitting}
        />
      </label>
      <Button type="submit" disabled={isSubmitting} className="mt-2 w-full">
        {isSubmitting ? "Sending..." : "Send code"}
      </Button>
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
      <label className="flex flex-col gap-1.5 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        6-digit verification code
        <Input
          type="text"
          name="otp"
          inputMode="numeric"
          autoComplete="one-time-code"
          maxLength={6}
          value={otp}
          onChange={(event) => onOtpChange(event.target.value)}
          disabled={isSubmitting}
          className="tabular-nums"
        />
      </label>
      <Button type="submit" disabled={isSubmitting} className="w-full">
        {isSubmitting ? "Verifying..." : "Verify code"}
      </Button>
      <div className="flex flex-col items-center gap-1">
        <Button
          variant="ghost"
          size="sm"
          onClick={onResend}
          disabled={cooldown > 0 || isSubmitting}
          className="text-[var(--md-sys-color-primary)]"
        >
          Resend code
        </Button>
        {cooldown > 0 && (
          <p className="text-xs tabular-nums text-[var(--md-sys-color-on-surface-variant)]">
            You can request a new code in {cooldown}s.
          </p>
        )}
        <Button
          variant="ghost"
          size="sm"
          onClick={onChangeEmail}
          disabled={isSubmitting}
        >
          Change email
        </Button>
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
      <label className="flex flex-col gap-1.5 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        New password
        <Input
          type="password"
          name="newPassword"
          autoComplete="new-password"
          value={newPassword}
          onChange={(event) => onNewPasswordChange(event.target.value)}
          disabled={isSubmitting}
        />
      </label>
      <label className="flex flex-col gap-1.5 text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        Confirm new password
        <Input
          type="password"
          name="confirmPassword"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={(event) => onConfirmPasswordChange(event.target.value)}
          disabled={isSubmitting}
        />
      </label>
      <Button type="submit" disabled={isSubmitting} className="w-full">
        {isSubmitting ? "Resetting..." : "Reset password"}
      </Button>
      {isTokenExpired && (
        <Button
          variant="ghost"
          size="sm"
          onClick={onRestart}
          className="text-[var(--md-sys-color-primary)]"
        >
          Request a new code
        </Button>
      )}
    </form>
  );
}
