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
  isTeamLead: boolean;
  defaultRoute: string;
}

export interface AdminDto {
  id: string;
  email: string;
  isActive: boolean;
  teamCount: number;
  activeUserCount: number;
  createdAt: string;
}

export interface CreateAdminRequest {
  email: string;
  password: string;
}

export interface ReassignTeamRequest {
  targetAdminId: string;
}

export interface ReassignTeamResultDto {
  teamId: string;
  newAdminId: string;
  tasksReassigned: number;
}

export interface ManagedUserDto {
  id: string;
  email: string;
  role: SystemRole;
  adminId: string;
  adminEmail: string;
  isActive: boolean;
  mustChangePassword: boolean;
  isTeamLead: boolean;
  createdAt: string;
}

export interface CreateUserRequest {
  email: string;
  password: string;
  adminId?: string;
}

export interface AdminResetPasswordRequest {
  newPassword: string;
}

export interface TeamDto {
  id: string;
  name: string;
  adminId: string;
  adminEmail: string;
  leadUserId: string | null;
  leadEmail: string | null;
  memberCount: number;
  createdAt: string;
}

export interface CreateTeamRequest {
  name: string;
  adminId?: string;
}

export interface TeamMemberDto {
  userId: string;
  email: string;
  isActive: boolean;
  role: TeamRole;
  joinedAt: string;
}

export interface UpsertTeamMemberRequest {
  role: TeamRole;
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
