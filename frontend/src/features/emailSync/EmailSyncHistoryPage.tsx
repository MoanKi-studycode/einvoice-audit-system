import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CloudDownloadOutlined, MailOutlined, ReloadOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Descriptions,
  Empty,
  List,
  Modal,
  Space,
  Spin,
  Table,
  Tag,
  Tooltip,
  Typography,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { Link } from 'react-router-dom';
import { emailSyncApi } from '../../api/endpoints/emailSync';
import { useAuth } from '../../context/AuthContext';
import type {
  EmailSyncBlockedReason,
  EmailSyncFileOutcome,
  EmailSyncLogDto,
  EmailSyncMessageDto,
  EmailSyncMessageStatus,
  EmailSyncRunStatus,
} from '../../types';
import { translateErrorCode } from '../../utils/apiErrorTranslator';
import { formatDateTimeVn, formatFileSize } from '../../utils/format';

const STATUS_QUERY_KEY = ['email-sync', 'status'] as const;
const LOGS_QUERY_KEY = ['email-sync', 'logs'] as const;
const PAGE_SIZE = 20;
const POLL_MS = 2000;

const RUN_STATUS: Record<EmailSyncRunStatus, { label: string; color: string }> = {
  QUEUED: { label: 'Đang chờ', color: 'default' },
  RUNNING: { label: 'Đang chạy', color: 'processing' },
  SUCCEEDED: { label: 'Thành công', color: 'success' },
  PARTIAL: { label: 'Có thư bị từ chối', color: 'warning' },
  FAILED: { label: 'Thất bại', color: 'error' },
  INTERRUPTED: { label: 'Bị gián đoạn', color: 'default' },
};

const MESSAGE_STATUS: Record<EmailSyncMessageStatus, { label: string; color: string }> = {
  IMPORTED: { label: 'Đã nạp hóa đơn', color: 'success' },
  DUPLICATE: { label: 'Trùng, bỏ qua', color: 'default' },
  NO_ATTACHMENTS: { label: 'Không có tệp hóa đơn', color: 'default' },
  REJECTED: { label: 'Bị từ chối', color: 'error' },
  TOO_LARGE: { label: 'Quá dung lượng', color: 'warning' },
  FAILED: { label: 'Lỗi tạm thời', color: 'warning' },
};

const FILE_OUTCOME: Record<EmailSyncFileOutcome, { label: string; color: string }> = {
  IMPORTED: { label: 'Đã nạp', color: 'success' },
  DUPLICATE: { label: 'Trùng', color: 'default' },
  REJECTED: { label: 'Từ chối', color: 'error' },
};

const BLOCKED_REASON: Record<EmailSyncBlockedReason, string> = {
  NOT_CONFIGURED: 'Chưa cấu hình hộp thư nhận hóa đơn. Quản trị viên cần khai báo tại mục Đồng bộ email.',
  CREDENTIAL_KEY_NOT_READY:
    'Máy chủ chưa có khóa mã hóa EMAIL_CREDENTIAL_KEY hợp lệ nên không mở được hộp thư.',
  PASSWORD_REENTRY_REQUIRED: 'Mật khẩu hộp thư đã lưu không còn giải mã được. Quản trị viên cần nhập lại mật khẩu.',
  PAUSED_AFTER_AUTH_FAILURE:
    'Đồng bộ tự động đang tạm dừng vì máy chủ mail từ chối đăng nhập. Quản trị viên cần kiểm tra và lưu lại cấu hình hộp thư.',
};

function isOpen(status: EmailSyncRunStatus | undefined): boolean {
  return status === 'QUEUED' || status === 'RUNNING';
}

function RunStatusTag({ status }: { status: EmailSyncRunStatus }) {
  const meta = RUN_STATUS[status];
  return <Tag color={meta.color}>{meta.label}</Tag>;
}

function LogDetailModal({ logId, onClose }: { logId: string | null; onClose: () => void }) {
  const { data, isLoading } = useQuery({
    queryKey: ['email-sync', 'log', logId],
    queryFn: () => emailSyncApi.log(logId ?? ''),
    enabled: logId !== null,
    refetchInterval: (query) => (isOpen(query.state.data?.log.status) ? POLL_MS : false),
  });

  const columns: ColumnsType<EmailSyncMessageDto> = [
    {
      title: 'Thư',
      key: 'mail',
      render: (_, item) => (
        <Space direction="vertical" size={0}>
          <Typography.Text strong>{item.subject ?? '(Không có tiêu đề)'}</Typography.Text>
          <Typography.Text type="secondary">{item.sender ?? '—'}</Typography.Text>
          <Typography.Text type="secondary">
            {item.sentAt ? formatDateTimeVn(item.sentAt) : '—'} · {formatFileSize(item.sizeBytes)}
          </Typography.Text>
        </Space>
      ),
    },
    {
      title: 'Kết quả',
      key: 'status',
      width: 220,
      render: (_, item) => (
        <Space direction="vertical" size={2}>
          <Tag color={MESSAGE_STATUS[item.status].color}>{MESSAGE_STATUS[item.status].label}</Tag>
          {item.errorCode && <Typography.Text type="secondary">{translateErrorCode(item.errorCode)}</Typography.Text>}
          {item.attempts > 1 && <Typography.Text type="secondary">Đã thử {item.attempts} lần</Typography.Text>}
        </Space>
      ),
    },
    {
      title: 'Tệp đính kèm',
      key: 'files',
      render: (_, item) =>
        item.files.length === 0 ? (
          <Typography.Text type="secondary">
            {item.filesIgnored > 0 ? `${item.filesIgnored} tệp không phải hóa đơn (bỏ qua)` : '—'}
          </Typography.Text>
        ) : (
          <List
            size="small"
            dataSource={item.files}
            renderItem={(file) => (
              <List.Item style={{ padding: '2px 0' }}>
                <Space wrap size={4}>
                  <Tag color={FILE_OUTCOME[file.outcome].color}>{FILE_OUTCOME[file.outcome].label}</Tag>
                  {file.invoiceId ? <Link to={`/invoices/${file.invoiceId}`}>{file.fileName}</Link> : file.fileName}
                  {file.errorCode && file.outcome === 'REJECTED' && (
                    <Typography.Text type="secondary">— {translateErrorCode(file.errorCode)}</Typography.Text>
                  )}
                </Space>
              </List.Item>
            )}
          />
        ),
    },
  ];

  return (
    <Modal open={logId !== null} onCancel={onClose} footer={null} width={1000} title="Chi tiết lượt đồng bộ">
      {isLoading || !data ? (
        <Spin />
      ) : (
        <Space direction="vertical" style={{ width: '100%' }}>
          <Descriptions size="small" column={3} bordered>
            <Descriptions.Item label="Trạng thái">
              <RunStatusTag status={data.log.status} />
            </Descriptions.Item>
            <Descriptions.Item label="Bắt đầu">{formatDateTimeVn(data.log.startedAt)}</Descriptions.Item>
            <Descriptions.Item label="Kết thúc">
              {data.log.finishedAt ? formatDateTimeVn(data.log.finishedAt) : '—'}
            </Descriptions.Item>
            <Descriptions.Item label="Thư đã xử lý">{data.log.messagesScanned}</Descriptions.Item>
            <Descriptions.Item label="Tệp đã nạp">{data.log.filesImported}</Descriptions.Item>
            <Descriptions.Item label="Tệp trùng">{data.log.filesDuplicate}</Descriptions.Item>
            <Descriptions.Item label="Tệp bị từ chối">{data.log.filesRejected}</Descriptions.Item>
            <Descriptions.Item label="Tệp bỏ qua">{data.log.filesIgnored}</Descriptions.Item>
            <Descriptions.Item label="Thư lỗi">{data.log.messagesFailed}</Descriptions.Item>
          </Descriptions>
          {data.log.errorCode && <Alert type="error" showIcon message={translateErrorCode(data.log.errorCode)} />}
          <Table
            rowKey="id"
            size="small"
            columns={columns}
            dataSource={data.messages}
            pagination={{ pageSize: 10, hideOnSinglePage: true }}
            locale={{ emptyText: <Empty description="Lượt này không có thư mới cần xử lý" /> }}
          />
        </Space>
      )}
    </Modal>
  );
}

export function EmailSyncHistoryPage() {
  const queryClient = useQueryClient();
  const { user } = useAuth();
  const [page, setPage] = useState(1);
  const [selectedLogId, setSelectedLogId] = useState<string | null>(null);

  const statusQuery = useQuery({
    queryKey: STATUS_QUERY_KEY,
    queryFn: emailSyncApi.status,
    refetchInterval: (query) => (isOpen(query.state.data?.lastRun?.status) ? POLL_MS : false),
  });

  const logsQuery = useQuery({
    queryKey: [...LOGS_QUERY_KEY, page],
    queryFn: () => emailSyncApi.logs(page, PAGE_SIZE),
    refetchInterval: (query) => (query.state.data?.items.some((item) => isOpen(item.status)) ? POLL_MS : false),
  });

  const runMutation = useMutation({
    mutationFn: emailSyncApi.run,
    onSuccess: async () => {
      message.success('Đã đưa lượt đồng bộ vào hàng chờ. Kết quả sẽ tự cập nhật trên bảng.');
      setPage(1);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: STATUS_QUERY_KEY }),
        queryClient.invalidateQueries({ queryKey: LOGS_QUERY_KEY }),
      ]);
    },
  });

  const status = statusQuery.data;
  const running = isOpen(status?.lastRun?.status);
  const blocked = status?.blockedReason ?? null;
  const canRun = status?.configured === true && blocked !== 'CREDENTIAL_KEY_NOT_READY' && blocked !== 'PASSWORD_REENTRY_REQUIRED';

  const columns: ColumnsType<EmailSyncLogDto> = [
    {
      title: 'Bắt đầu',
      dataIndex: 'startedAt',
      width: 170,
      render: (value: string) => formatDateTimeVn(value),
    },
    {
      title: 'Cách chạy',
      key: 'trigger',
      width: 170,
      render: (_, item) =>
        item.trigger === 'MANUAL' ? (
          <Space direction="vertical" size={0}>
            <span>Chạy tay</span>
            {item.requestedByName && <Typography.Text type="secondary">{item.requestedByName}</Typography.Text>}
          </Space>
        ) : (
          'Tự động theo lịch'
        ),
    },
    {
      title: 'Trạng thái',
      key: 'status',
      width: 230,
      render: (_, item) => (
        <Space direction="vertical" size={2}>
          <RunStatusTag status={item.status} />
          {item.errorCode && <Typography.Text type="secondary">{translateErrorCode(item.errorCode)}</Typography.Text>}
        </Space>
      ),
    },
    { title: 'Thư xử lý', dataIndex: 'messagesScanned', width: 90, align: 'right' },
    { title: 'Tệp đã nạp', dataIndex: 'filesImported', width: 100, align: 'right' },
    { title: 'Tệp trùng', dataIndex: 'filesDuplicate', width: 90, align: 'right' },
    {
      title: 'Bị từ chối',
      key: 'rejected',
      width: 100,
      align: 'right',
      render: (_, item) =>
        item.filesRejected + item.messagesFailed > 0 ? (
          <Typography.Text type="danger">{item.filesRejected + item.messagesFailed}</Typography.Text>
        ) : (
          0
        ),
    },
    {
      title: '',
      key: 'actions',
      width: 100,
      render: (_, item) => (
        <Button size="small" onClick={() => setSelectedLogId(item.id)}>
          Chi tiết
        </Button>
      ),
    },
  ];

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card
        title={
          <Space>
            <MailOutlined />
            Lịch sử đồng bộ hóa đơn từ email
          </Space>
        }
        extra={
          <Space>
            <Button
              icon={<ReloadOutlined />}
              onClick={() => {
                void statusQuery.refetch();
                void logsQuery.refetch();
              }}
            >
              Làm mới
            </Button>
            <Tooltip title={running ? 'Đang có lượt đồng bộ chạy' : undefined}>
              <Button
                type="primary"
                icon={<CloudDownloadOutlined />}
                loading={runMutation.isPending}
                disabled={!canRun || running}
                onClick={() => runMutation.mutate()}
              >
                Đồng bộ ngay
              </Button>
            </Tooltip>
          </Space>
        }
      >
        <Space direction="vertical" style={{ width: '100%' }}>
          {statusQuery.isLoading ? (
            <Spin />
          ) : status?.configured ? (
            <Descriptions size="small" column={2}>
              <Descriptions.Item label="Hộp thư">{status.mailbox}</Descriptions.Item>
              <Descriptions.Item label="Đồng bộ tự động">
                {status.isEnabled && status.schedulerEnabled
                  ? `Bật, mỗi ${status.intervalMinutes} phút`
                  : status.isEnabled
                    ? 'Đã bật trong cấu hình nhưng máy chủ đang tắt lịch tự động (EMAIL_SYNC_ENABLED)'
                    : 'Tắt (chỉ chạy tay)'}
              </Descriptions.Item>
            </Descriptions>
          ) : null}
          {blocked && (
            <Alert
              type={blocked === 'NOT_CONFIGURED' ? 'info' : 'warning'}
              showIcon
              message={BLOCKED_REASON[blocked]}
              action={
                user?.role === 'ADMIN' ? (
                  <Link to="/admin/email-sync">
                    <Button size="small">Mở cấu hình</Button>
                  </Link>
                ) : undefined
              }
            />
          )}
          <Alert
            type="info"
            showIcon
            message="Cách hệ thống đọc hộp thư"
            description="Hệ thống chỉ đọc (không xóa, không đánh dấu đã đọc) các thư từ ngày đã cấu hình, lấy tệp XML, PDF hoặc ZIP đính kèm và nạp như hóa đơn đầu vào rồi chạy hậu kiểm đầy đủ. Mỗi thư chỉ được xử lý một lần; tệp độc hại hoặc không hợp lệ bị chặn và ghi lại tại đây."
          />
        </Space>
      </Card>

      <Card title="Các lượt đồng bộ">
        <Table
          rowKey="id"
          columns={columns}
          dataSource={logsQuery.data?.items ?? []}
          loading={logsQuery.isLoading}
          scroll={{ x: 1050 }}
          locale={{ emptyText: <Empty description="Chưa có lượt đồng bộ nào" /> }}
          pagination={{
            current: page,
            pageSize: PAGE_SIZE,
            total: logsQuery.data?.totalCount ?? 0,
            onChange: setPage,
            showTotal: (total) => `${total} lượt`,
          }}
        />
      </Card>

      <LogDetailModal logId={selectedLogId} onClose={() => setSelectedLogId(null)} />
    </Space>
  );
}
