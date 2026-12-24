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

export interface ReassignUserRequest {
  targetAdminId: string;
}

export interface ReassignUserResultDto {
  userId: string;
  oldAdminId: string;
  newAdminId: string;
  tasksUnassigned: number;
}

export interface DeletedTeamDto {
  id: string;
  name: string;
  adminId: string;
  adminEmail: string;
  adminIsActive: boolean;
  deletedById: string | null;
  deletedByEmail: string | null;
  deletedAt: string;
  taskCount: number;
}

export interface RestoreTeamRequest {
  targetAdminId?: string | null;
}

export interface ManagedUserDto {
  id: string;
  email: string;
  role: SystemRole;
  adminId: string;
  adminEmail: string;
  adminIsActive: boolean;
  isActive: boolean;
  mustChangePassword: boolean;
  isTeamLead: boolean;
  createdAt: string;
}

export interface ReactivateUserRequest {
  targetAdminId?: string | null;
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

export interface AssigneeOptionDto {
  userId: string;
  email: string;
  roleLabel: string;
}

export interface TaskStatusCountsDto {
  toDo: number;
  inProgress: number;
  done: number;
}

export interface TaskDto {
  id: string;
  teamId: string;
  title: string;
  description: string | null;
  status: WorkStatus;
  priority: TaskPriority;
  assigneeId: string | null;
  assigneeEmail: string | null;
  createdById: string;
  createdByEmail: string;
  dueDate: string | null;
  createdAt: string;
  updatedAt: string;
  lastStatusChangedById: string | null;
  lastStatusChangedByEmail: string | null;
  lastStatusChangedFrom: WorkStatus | null;
  lastStatusChangedAt: string | null;
  rowVersion: string;
}

export interface PagedTasksDto {
  items: TaskDto[];
  totalCount: number;
  page: number;
  pageSize: number;
  statusCounts: TaskStatusCountsDto;
}

export interface CreateTaskRequest {
  title: string;
  description?: string | null;
  priority: TaskPriority;
  assigneeId?: string | null;
  dueDate?: string | null;
}

export interface UpdateTaskRequest {
  title: string;
  description?: string | null;
  priority: TaskPriority;
  assigneeId?: string | null;
  dueDate?: string | null;
  rowVersion: string;
}

export interface UpdateTaskStatusRequest {
  status: WorkStatus;
  rowVersion: string;
}

export interface DeletedTaskDto {
  id: string;
  teamId: string;
  title: string;
  status: WorkStatus;
  priority: TaskPriority;
  assigneeId: string | null;
  assigneeEmail: string | null;
  assigneeIsActive: boolean;
  deletedById: string | null;
  deletedByEmail: string | null;
  deletedAt: string;
}
