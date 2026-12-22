import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { ForgotPasswordPage } from "../../../features/auth/ForgotPasswordPage";
import { CURRENT_USER_QUERY_KEY } from "../../../features/auth/useCurrentUser";
import { clearCsrfTokenCache, resetApiHandlers } from "../../../lib/apiClient";

const API_URL = "https://localhost:7001";
const server = setupServer();

beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => {
  server.resetHandlers();
  clearCsrfTokenCache();
  resetApiHandlers();
});
afterAll(() => server.close());

function LoginProbe() {
  const location = useLocation();
  const state = location.state as { resetSuccess?: boolean } | null;
  return <div>LOGIN_PROBE:{String(state?.resetSuccess === true)}</div>;
}

function renderForgot(seedForcedUser = false) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  if (seedForcedUser) {
    queryClient.setQueryData(CURRENT_USER_QUERY_KEY, {
      id: "u1",
      email: "u@example.com",
      role: "Admin",
      adminId: null,
      mustChangePassword: true,
      isTeamLead: false,
      defaultRoute: "/admin"
    });
  }

  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={["/forgot-password"]}>
        <Routes>
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route path="/login" element={<LoginProbe />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );
  return queryClient;
}

describe("ForgotPasswordPage", () => {
  it("completes 3-step flow, clears cached forced user, refreshes CSRF, and navigates to /login", async () => {
    let csrfCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => {
        csrfCalls += 1;
        return HttpResponse.json({ token: `csrf-${csrfCalls}` });
      }),
      http.post(`${API_URL}/api/auth/forgot-password`, () =>
        HttpResponse.json({
          message: "If an account exists for that email, a verification code has been sent."
        })
      ),
      http.post(`${API_URL}/api/auth/verify-reset-otp`, () =>
        HttpResponse.json({ resetToken: "A".repeat(64) })
      ),
      http.post(`${API_URL}/api/auth/reset-password`, () => new HttpResponse(null, { status: 204 }))
    );

    const queryClient = renderForgot(true);
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Send code" }));

    await waitFor(() =>
      expect(
        screen.getByText("If an account exists for that email, a verification code has been sent.")
      ).toBeInTheDocument()
    );
    expect(screen.getByRole("button", { name: "Resend code" })).toBeDisabled();

    fireEvent.change(screen.getByLabelText("6-digit verification code"), { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "Verify code" }));

    await waitFor(() => expect(screen.getByLabelText("New password")).toBeInTheDocument());

    // Confirm mismatch stays on Step 3
    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "Mismatch1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));
    expect(screen.getByText("Passwords do not match.")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));

    await waitFor(() => expect(screen.getByText("LOGIN_PROBE:true")).toBeInTheDocument());
    expect(queryClient.getQueryData(CURRENT_USER_QUERY_KEY)).toBeNull();
    expect(csrfCalls).toBe(2);
  });

  it("shows 429 inline error and Step 3 expired-token recovery button", async () => {
    let step = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/forgot-password`, () => {
        step += 1;
        if (step === 1) {
          return HttpResponse.json(
            { status: 429, title: "Too many requests. Try again later." },
            { status: 429 }
          );
        }
        return HttpResponse.json({
          message: "If an account exists for that email, a verification code has been sent."
        });
      }),
      http.post(`${API_URL}/api/auth/verify-reset-otp`, () =>
        HttpResponse.json({ resetToken: "B".repeat(64) })
      ),
      http.post(`${API_URL}/api/auth/reset-password`, () =>
        HttpResponse.json(
          { status: 400, title: "Invalid or expired reset session." },
          { status: 400 }
        )
      )
    );

    renderForgot();
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Send code" }));
    await waitFor(() =>
      expect(screen.getByText("Too many requests. Try again later.")).toBeInTheDocument()
    );

    fireEvent.click(screen.getByRole("button", { name: "Send code" }));
    await waitFor(() => expect(screen.getByLabelText("6-digit verification code")).toBeInTheDocument());

    fireEvent.change(screen.getByLabelText("6-digit verification code"), { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "Verify code" }));
    await waitFor(() => expect(screen.getByLabelText("New password")).toBeInTheDocument());

    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));

    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Request a new code" })).toBeInTheDocument()
    );
    fireEvent.click(screen.getByRole("button", { name: "Request a new code" }));
    expect(screen.getByLabelText("Email")).toHaveValue("u@example.com");
  });

  it("shows invalid OTP 400 inline error and recovers on RESET_SESSION_INVALID code", async () => {
    let verifyCalls = 0;
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/forgot-password`, () =>
        HttpResponse.json({
          message: "If an account exists for that email, a verification code has been sent."
        })
      ),
      http.post(`${API_URL}/api/auth/verify-reset-otp`, () => {
        verifyCalls += 1;
        if (verifyCalls === 1) {
          return HttpResponse.json(
            { status: 400, title: "Invalid or expired verification code." },
            { status: 400 }
          );
        }
        return HttpResponse.json({ resetToken: "C".repeat(64) });
      }),
      http.post(`${API_URL}/api/auth/reset-password`, () =>
        HttpResponse.json(
          { status: 400, title: "Session expired.", code: "RESET_SESSION_INVALID" },
          { status: 400 }
        )
      )
    );

    renderForgot();
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Send code" }));
    await waitFor(() => expect(screen.getByLabelText("6-digit verification code")).toBeInTheDocument());

    fireEvent.change(screen.getByLabelText("6-digit verification code"), { target: { value: "000000" } });
    fireEvent.click(screen.getByRole("button", { name: "Verify code" }));
    await waitFor(() =>
      expect(screen.getByText("Invalid or expired verification code.")).toBeInTheDocument()
    );

    fireEvent.change(screen.getByLabelText("6-digit verification code"), { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "Verify code" }));
    await waitFor(() => expect(screen.getByLabelText("New password")).toBeInTheDocument());

    fireEvent.change(screen.getByLabelText("New password"), { target: { value: "NewPass1!" } });
    fireEvent.change(screen.getByLabelText("Confirm new password"), { target: { value: "NewPass1!" } });
    fireEvent.click(screen.getByRole("button", { name: "Reset password" }));

    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Request a new code" })).toBeInTheDocument()
    );
  });

  it("clears OTP input when clicking Resend code after cooldown", async () => {
    vi.useFakeTimers();
    try {
      server.use(
        http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
        http.post(`${API_URL}/api/auth/forgot-password`, () =>
          HttpResponse.json({
            message: "If an account exists for that email, a verification code has been sent."
          })
        )
      );

      renderForgot();
      fireEvent.change(screen.getByLabelText("Email"), { target: { value: "u@example.com" } });
      fireEvent.click(screen.getByRole("button", { name: "Send code" }));
      await act(async () => {
        await Promise.resolve();
        await Promise.resolve();
      });

      const otpInput = screen.getByLabelText("6-digit verification code");
      fireEvent.change(otpInput, { target: { value: "123456" } });
      expect(otpInput).toHaveValue("123456");

      await act(async () => {
        vi.advanceTimersByTime(60_000);
      });

      const resendBtn = screen.getByRole("button", { name: "Resend code" });
      expect(resendBtn).not.toBeDisabled();
      fireEvent.click(resendBtn);

      await act(async () => {
        await Promise.resolve();
        await Promise.resolve();
      });

      expect(screen.getByLabelText("6-digit verification code")).toHaveValue("");
    } finally {
      vi.useRealTimers();
    }
  });

  it("returns to Step 1 and clears OTP when clicking Change email on Step 2", async () => {
    server.use(
      http.get(`${API_URL}/api/auth/antiforgery`, () => HttpResponse.json({ token: "csrf-1" })),
      http.post(`${API_URL}/api/auth/forgot-password`, () =>
        HttpResponse.json({
          message: "If an account exists for that email, a verification code has been sent."
        })
      )
    );

    renderForgot();
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "typo@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Send code" }));
    await waitFor(() => expect(screen.getByLabelText("6-digit verification code")).toBeInTheDocument());

    fireEvent.change(screen.getByLabelText("6-digit verification code"), { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "Change email" }));

    expect(screen.getByLabelText("Email")).toHaveValue("typo@example.com");
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });
});
