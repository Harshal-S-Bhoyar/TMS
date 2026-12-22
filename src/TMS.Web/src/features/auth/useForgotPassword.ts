import { useEffect, useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router-dom";
import { apiRequest, clearCsrfTokenCache, refreshCsrfToken, type ApiError } from "../../lib/apiClient";
import type {
  ForgotPasswordDto,
  ForgotPasswordRequest,
  ResetPasswordRequest,
  ResetTokenDto,
  VerifyResetOtpRequest
} from "../../types/api";
import { CURRENT_USER_QUERY_KEY } from "./useCurrentUser";

const RESEND_COOLDOWN_SECONDS = 60;
const RESET_SESSION_INVALID_CODE = "RESET_SESSION_INVALID";

export function useForgotPassword() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const [step, setStep] = useState<1 | 2 | 3>(1);
  const [email, setEmail] = useState("");
  const [otp, setOtp] = useState("");
  const [resetToken, setResetToken] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [notice, setNotice] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [cooldown, setCooldown] = useState(0);
  const [isTokenExpired, setIsTokenExpired] = useState(false);

  const isCoolingDown = cooldown > 0;

  useEffect(() => {
    if (!isCoolingDown) {
      return;
    }

    const timer = window.setInterval(() => {
      setCooldown((prev) => (prev > 1 ? prev - 1 : 0));
    }, 1000);

    return () => {
      window.clearInterval(timer);
    };
  }, [isCoolingDown]);

  function handleEmailChange(value: string) {
    setEmail(value);
    setOtp("");
    setResetToken("");
    setIsTokenExpired(false);
  }

  function handleRestart() {
    setStep(1);
    setOtp("");
    setResetToken("");
    setNewPassword("");
    setConfirmPassword("");
    setErrorMessage(null);
    setNotice(null);
    setIsTokenExpired(false);
  }

  async function requestOtp() {
    const payload: ForgotPasswordRequest = { email: email.trim() };
    const result = await apiRequest<ForgotPasswordDto>("/api/auth/forgot-password", {
      method: "POST",
      body: payload,
      skipAuthRedirect: true
    });
    setNotice(result.message);
    setCooldown(RESEND_COOLDOWN_SECONDS);
    setStep(2);
  }

  async function handleStep1Submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setErrorMessage(null);
    setNotice(null);
    if (email.trim().length === 0) {
      setErrorMessage("Please enter your email address.");
      return;
    }
    setIsSubmitting(true);
    try {
      await requestOtp();
    } catch (error) {
      setErrorMessage((error as ApiError).title || "Could not send verification code.");
    } finally {
      setIsSubmitting(false);
    }
  }

  async function handleResend() {
    if (cooldown > 0 || isSubmitting) {
      return;
    }
    setErrorMessage(null);
    setOtp("");
    setIsSubmitting(true);
    try {
      await requestOtp();
    } catch (error) {
      setErrorMessage((error as ApiError).title || "Could not resend verification code.");
    } finally {
      setIsSubmitting(false);
    }
  }

  async function handleStep2Submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setErrorMessage(null);
    const trimmedOtp = otp.trim();
    if (!/^\d{6}$/.test(trimmedOtp)) {
      setErrorMessage("Enter the 6-digit verification code.");
      return;
    }
    setIsSubmitting(true);
    try {
      const payload: VerifyResetOtpRequest = { email: email.trim(), otp: trimmedOtp };
      const result = await apiRequest<ResetTokenDto>("/api/auth/verify-reset-otp", {
        method: "POST",
        body: payload,
        skipAuthRedirect: true
      });
      setResetToken(result.resetToken);
      setIsTokenExpired(false);
      setStep(3);
    } catch (error) {
      setErrorMessage((error as ApiError).title || "Invalid or expired verification code.");
    } finally {
      setIsSubmitting(false);
    }
  }

  async function handleStep3Submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setErrorMessage(null);
    if (newPassword.length === 0 || confirmPassword.length === 0) {
      setErrorMessage("Please fill in both password fields.");
      return;
    }
    if (newPassword !== confirmPassword) {
      setErrorMessage("Passwords do not match.");
      return;
    }
    setIsSubmitting(true);
    try {
      const payload: ResetPasswordRequest = { email: email.trim(), resetToken, newPassword };
      await apiRequest<void>("/api/auth/reset-password", {
        method: "POST",
        body: payload,
        skipAuthRedirect: true
      });
      await queryClient.cancelQueries({ queryKey: CURRENT_USER_QUERY_KEY });
      queryClient.clear();
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
      try {
        await refreshCsrfToken();
      } catch (csrfError) {
        console.error("Failed to refresh CSRF token after password reset", csrfError);
        clearCsrfTokenCache();
      }
      navigate("/login", { replace: true, state: { resetSuccess: true } });
    } catch (error) {
      const apiError = error as ApiError;
      setErrorMessage(apiError.title || "Could not reset password.");
      if (apiError.code === RESET_SESSION_INVALID_CODE || apiError.title === "Invalid or expired reset session.") {
        setIsTokenExpired(true);
      }
    } finally {
      setIsSubmitting(false);
    }
  }

  return {
    step,
    email,
    otp,
    newPassword,
    confirmPassword,
    notice,
    errorMessage,
    isSubmitting,
    cooldown,
    isTokenExpired,
    setOtp,
    setNewPassword,
    setConfirmPassword,
    handleEmailChange,
    handleRestart,
    handleStep1Submit,
    handleResend,
    handleStep2Submit,
    handleStep3Submit
  };
}
