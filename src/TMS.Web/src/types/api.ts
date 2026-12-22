export type SystemRole = "SuperAdmin" | "Admin" | "Standard";
export type TeamRole = "Member" | "TeamLead";
export type WorkStatus = "ToDo" | "InProgress" | "Done";
export type TaskPriority = "Low" | "Medium" | "High";

export interface AntiforgeryTokenDto {
  token: string;
}

export interface ProblemDetails {
  status?: number;
  title?: string;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
}

export interface UserDto {
  id: string;
  email: string;
  role: SystemRole;
  adminId: string | null;
  mustChangePassword: boolean;
}

export interface LoginRequest {
  email: string;
  password: string;
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface ForgotPasswordRequest {
  email: string;
}

export interface ForgotPasswordDto {
  message: string;
}

export interface VerifyResetOtpRequest {
  email: string;
  otp: string;
}

export interface ResetTokenDto {
  resetToken: string;
}

export interface ResetPasswordRequest {
  email: string;
  resetToken: string;
  newPassword: string;
}
