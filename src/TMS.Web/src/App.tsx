import { useEffect } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Route, Routes, useNavigate } from "react-router-dom";
import { DashboardLayout } from "./components/DashboardLayout";
import { AuthGuard } from "./features/auth/AuthGuard";
import { ChangePasswordPage } from "./features/auth/ChangePasswordPage";
import { ForgotPasswordPage } from "./features/auth/ForgotPasswordPage";
import { LoginPage } from "./features/auth/LoginPage";
import { CURRENT_USER_QUERY_KEY } from "./features/auth/useCurrentUser";
import { AdminManagementPage } from "./features/super-admin/AdminManagementPage";
import { TaskTablePage } from "./features/tasks/TaskTablePage";
import { TrashPage } from "./features/tasks/TrashPage";
import { TeamManagementPage } from "./features/teams/TeamManagementPage";
import {
  resetApiHandlers,
  setRedirectHandler,
  setUnauthorizedHandler
} from "./lib/apiClient";

function RouterBridge() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  useEffect(() => {
    setRedirectHandler((path) => navigate(path, { replace: true }));
    setUnauthorizedHandler(() => {
      queryClient.clear();
      queryClient.setQueryData(CURRENT_USER_QUERY_KEY, null);
    });

    return () => {
      resetApiHandlers();
    };
  }, [navigate, queryClient]);

  return null;
}

export function App() {
  return (
    <>
      <RouterBridge />
      <Routes>
        <Route
          path="/login"
          element={
            <AuthGuard>
              <LoginPage />
            </AuthGuard>
          }
        />
        <Route
          path="/forgot-password"
          element={
            <AuthGuard>
              <ForgotPasswordPage />
            </AuthGuard>
          }
        />
        <Route
          path="/change-password"
          element={
            <AuthGuard>
              <ChangePasswordPage />
            </AuthGuard>
          }
        />
        <Route
          path="/super-admin"
          element={
            <AuthGuard>
              <DashboardLayout>
                <AdminManagementPage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/admin"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TeamManagementPage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/teams"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TeamManagementPage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/trash"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TrashPage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/teams/:teamId/tasks"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TaskTablePage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/team-lead"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TaskTablePage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/member"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TaskTablePage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="/"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TaskTablePage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
        <Route
          path="*"
          element={
            <AuthGuard>
              <DashboardLayout>
                <TaskTablePage />
              </DashboardLayout>
            </AuthGuard>
          }
        />
      </Routes>
    </>
  );
}
