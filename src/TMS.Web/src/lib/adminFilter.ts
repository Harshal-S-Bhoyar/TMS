const UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function parseAdminIdParam(searchParams: URLSearchParams): string | undefined {
  const raw = searchParams.get("adminId");
  if (!raw) {
    return undefined;
  }

  const trimmed = raw.trim();
  if (!UUID_PATTERN.test(trimmed)) {
    return undefined;
  }

  return trimmed;
}

export function withAdminId(path: string, adminId?: string): string {
  if (!adminId) {
    return path;
  }

  const separator = path.includes("?") ? "&" : "?";
  return `${path}${separator}adminId=${encodeURIComponent(adminId)}`;
}
