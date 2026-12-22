import { Button } from "../../components/ui/button";
import { Dialog } from "../../components/ui/dialog";
import type { TeamMemberDto } from "../../types/api";

export interface RemoveMemberDialogProps {
  teamName: string;
  member: TeamMemberDto | null;
  isRemoving: boolean;
  onCancel: () => void;
  onConfirm: () => void;
}

export function RemoveMemberDialog({
  teamName,
  member,
  isRemoving,
  onCancel,
  onConfirm
}: RemoveMemberDialogProps) {
  return (
    <Dialog
      open={member !== null}
      onOpenChange={(open) => {
        if (!open && !isRemoving) {
          onCancel();
        }
      }}
      title="Remove member"
      description={
        member
          ? `Remove ${member.email} from ${teamName}? Their active open tasks in this team will be unassigned.`
          : undefined
      }
    >
      <div className="flex items-center justify-end gap-2">
        <Button variant="outline" onClick={onCancel} disabled={isRemoving}>
          Cancel
        </Button>
        <Button variant="danger" onClick={onConfirm} disabled={isRemoving}>
          {isRemoving ? "Removing..." : "Confirm remove"}
        </Button>
      </div>
    </Dialog>
  );
}
