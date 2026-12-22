import { Link } from "react-router-dom";
import { ForgotEmailStep, ForgotOtpStep, ForgotResetStep } from "./ForgotPasswordSteps";
import { useForgotPassword } from "./useForgotPassword";

export function ForgotPasswordPage() {
  const flow = useForgotPassword();

  return (
    <main className="flex min-h-dvh items-center justify-center bg-[var(--md-sys-color-surface)] p-6">
      <section className="w-full max-w-md rounded-xl border border-[var(--md-sys-color-outline-variant)] bg-[var(--md-sys-color-surface-container-low)] p-8">
        <div className="mb-6 flex items-center gap-3">
          <span className="material-symbols-rounded text-[var(--md-sys-color-primary)]">mail_lock</span>
          <div>
            <h1 className="text-2xl font-medium text-balance text-[var(--md-sys-color-on-surface)]">
              Reset password
            </h1>
            <p className="text-sm text-[var(--md-sys-color-on-surface-variant)]">Step {flow.step} of 3</p>
          </div>
        </div>

        {flow.notice && (
          <div
            role="status"
            className="mb-4 rounded-lg bg-[var(--md-sys-color-primary-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-primary-container)]"
          >
            {flow.notice}
          </div>
        )}

        {flow.errorMessage && (
          <div
            role="alert"
            className="mb-4 rounded-lg bg-[var(--md-sys-color-error-container)] px-4 py-3 text-sm text-[var(--md-sys-color-on-error-container)]"
          >
            {flow.errorMessage}
          </div>
        )}

        {flow.step === 1 && (
          <ForgotEmailStep
            email={flow.email}
            isSubmitting={flow.isSubmitting}
            onEmailChange={flow.handleEmailChange}
            onSubmit={(event) => void flow.handleStep1Submit(event)}
          />
        )}

        {flow.step === 2 && (
          <ForgotOtpStep
            otp={flow.otp}
            cooldown={flow.cooldown}
            isSubmitting={flow.isSubmitting}
            onOtpChange={flow.setOtp}
            onSubmit={(event) => void flow.handleStep2Submit(event)}
            onResend={() => void flow.handleResend()}
            onChangeEmail={flow.handleRestart}
          />
        )}

        {flow.step === 3 && (
          <ForgotResetStep
            newPassword={flow.newPassword}
            confirmPassword={flow.confirmPassword}
            isSubmitting={flow.isSubmitting}
            isTokenExpired={flow.isTokenExpired}
            onNewPasswordChange={flow.setNewPassword}
            onConfirmPasswordChange={flow.setConfirmPassword}
            onSubmit={(event) => void flow.handleStep3Submit(event)}
            onRestart={flow.handleRestart}
          />
        )}

        <div className="mt-5 text-center">
          <Link to="/login" className="text-sm font-medium text-[var(--md-sys-color-on-surface-variant)] hover:underline">
            Back to sign in
          </Link>
        </div>
      </section>
    </main>
  );
}
