import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import { Textarea } from '@/shared/components/ui/Input';

export default function MessageComposer({
  recipientName,
  draft,
  sendError,
  isPending,
  sendingHere,
  disabled,
  onDraftChange,
  onSubmit,
}) {
  return (
    <form onSubmit={onSubmit} className="shrink-0 space-y-3 border-t border-border p-3 sm:p-4">
      {sendError && (
        <div role="alert" className="rounded-lg bg-danger-subtle p-3 text-caption text-danger-strong">
          <p>{sendError}</p>
          <p className="mt-1">Nội dung tin nhắn vẫn được giữ lại bên dưới.</p>
        </div>
      )}

      <div className="flex items-end gap-2">
        <Textarea
          value={draft}
          rows={2}
          maxLength={4000}
          disabled={sendingHere || disabled}
          onChange={(event) => onDraftChange(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
              event.preventDefault();
              onSubmit();
            }
          }}
          placeholder="Nhập tin nhắn…"
          aria-label={`Nhập tin nhắn cho ${recipientName}`}
          className="min-h-11 flex-1 resize-none"
        />

        <Button
          type="submit"
          disabled={isPending || !draft.trim() || disabled}
          loading={sendingHere}
          icon={<Icon name="send" size="sm" />}
        >
          {sendingHere ? 'Đang gửi…' : sendError ? 'Thử gửi lại' : 'Gửi'}
        </Button>
      </div>

      <p className="hidden text-[11px] text-fg-secondary sm:block">Enter để gửi · Shift + Enter để xuống dòng</p>
    </form>
  );
}
