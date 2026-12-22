import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { HistoryOutlined, ReloadOutlined } from '@ant-design/icons';
import {
  Button,
  Card,
  Col,
  DatePicker,
  Row,
  Select,
  Space,
  Table,
  Tag,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import type { Dayjs } from 'dayjs';
import { adminApi } from '../../api/endpoints/admin';
import type { AuditLogDto, AuditLogListQuery } from '../../types';
import { formatDateTimeVn } from '../../utils/format';

const { RangePicker } = DatePicker;

const ACTION_COLORS: Record<string, string> = {
  LOGIN: 'blue',
  UPLOAD: 'green',
  VERIFY: 'cyan',
  SOFT_DELETE: 'red',
  RESTORE: 'lime',
  DOWNLOAD: 'purple',
  RECONCILE: 'geekblue',
  CONFIG_UPDATE: 'gold',
  SECURITY_REJECTED: 'magenta',
  REFRESH_TOKEN_REUSE: 'volcano',
};

const ACTION_LABELS: Record<string, string> = {
  LOGIN: 'Đăng nhập',
  UPLOAD: 'Tải lên hóa đơn',
  VERIFY: 'Kiểm tra / Xác minh',
  SOFT_DELETE: 'Xóa hóa đơn',
  RESTORE: 'Khôi phục hóa đơn',
  DOWNLOAD: 'Tải tệp / Xuất báo cáo',
  RECONCILE: 'Đối chiếu CQT',
  CONFIG_UPDATE: 'Cập nhật cấu hình',
  SECURITY_REJECTED: 'Tệp không an toàn',
  REFRESH_TOKEN_REUSE: 'Phát hiện dùng lại phiên đăng nhập',
  EMAIL_SYNC: 'Đồng bộ email',
  EMAIL_IMPORT: 'Nạp thư từ email',
};

const ACTION_OPTIONS = Object.entries(ACTION_LABELS).map(([value, label]) => ({ value, label }));

const ENTITY_TYPE_LABELS: Record<string, string> = {
  Invoice: 'Hóa đơn',
  InvoiceFile: 'Tệp hóa đơn',
  InvoiceBatchExport: 'Gói ZIP xuất hàng loạt',
  Upload: 'Tải lên tệp',
  ReconciliationSession: 'Phiên đối chiếu CQT',
  Company: 'Thông tin doanh nghiệp',
  User: 'Tài khoản người dùng',
  EmailSyncConfig: 'Cấu hình hộp thư',
  EmailSyncLog: 'Lượt đồng bộ email',
  EmailSyncMessage: 'Thư đã đồng bộ',
};

function formatPayloadPreview(payloadJson: string | null): string {
  if (!payloadJson) {
    return '—';
  }
  try {
    return JSON.stringify(JSON.parse(payloadJson), null, 2);
  } catch {
    return payloadJson;
  }
}

export function AuditLogsPage() {
  const [action, setAction] = useState<string | undefined>(undefined);
  const [userId, setUserId] = useState<string | undefined>(undefined);
  const [dateRange, setDateRange] = useState<[Dayjs | null, Dayjs | null] | null>(null);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(50);

  const queryParams: AuditLogListQuery = {
    action,
    userId,
    fromDate: dateRange?.[0] ? dateRange[0].format('YYYY-MM-DD') : undefined,
    toDate: dateRange?.[1] ? dateRange[1].format('YYYY-MM-DD') : undefined,
    page,
    pageSize,
  };

  const { data: users } = useQuery({
    queryKey: ['admin-users'],
    queryFn: () => adminApi.listUsers(),
  });

  const { data, isLoading, isFetching, refetch } = useQuery({
    queryKey: ['admin-audit-logs', queryParams],
    queryFn: () => adminApi.listAuditLogs(queryParams),
  });

  const columns: ColumnsType<AuditLogDto> = [
    {
      title: 'Thời gian',
      dataIndex: 'createdAt',
      key: 'createdAt',
      width: 175,
      render: (ts: string) => formatDateTimeVn(ts),
    },
    {
      title: 'Hành động',
      dataIndex: 'action',
      key: 'action',
      width: 180,
      render: (act: string) => <Tag color={ACTION_COLORS[act] ?? 'default'}>{ACTION_LABELS[act] ?? act}</Tag>,
    },
    {
      title: 'Người thực hiện',
      dataIndex: 'userEmail',
      key: 'userEmail',
      width: 210,
      render: (email: string | null) => email || <Typography.Text type="secondary">Hệ thống</Typography.Text>,
    },
    {
      title: 'Đối tượng',
      key: 'entity',
      width: 210,
      render: (_, record) => (
        <Space direction="vertical" size={0}>
          <Typography.Text strong>{ENTITY_TYPE_LABELS[record.entityType] ?? record.entityType}</Typography.Text>
          {record.entityId && (
            <Typography.Text code style={{ fontSize: 11 }}>
              {record.entityId}
            </Typography.Text>
          )}
        </Space>
      ),
    },
    {
      title: 'Địa chỉ IP',
      dataIndex: 'ipAddress',
      key: 'ipAddress',
      width: 130,
      render: (ip: string | null) => ip || '—',
    },
    {
      title: 'Chi tiết sự kiện',
      dataIndex: 'payloadJson',
      key: 'payloadJson',
      render: (json: string | null) =>
        json ? (
          <Typography.Text
            code
            ellipsis={{ tooltip: formatPayloadPreview(json) }}
            style={{ maxWidth: 340, display: 'inline-block', fontSize: 12 }}
          >
            {json}
          </Typography.Text>
        ) : (
          '—'
        ),
    },
  ];

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Card>
        <Row gutter={[12, 12]} align="middle">
          <Col xs={24} sm={12} md={6}>
            <Select<string>
              allowClear
              style={{ width: '100%' }}
              placeholder="Lọc theo hành động"
              value={action}
              onChange={(val) => {
                setAction(val);
                setPage(1);
              }}
              options={ACTION_OPTIONS}
            />
          </Col>

          <Col xs={24} sm={12} md={6}>
            <Select<string>
              allowClear
              style={{ width: '100%' }}
              placeholder="Tìm và lọc theo người dùng"
              showSearch
              optionFilterProp="label"
              notFoundContent="Không tìm thấy người dùng phù hợp"
              value={userId}
              onChange={(val) => {
                setUserId(val);
                setPage(1);
              }}
              options={(users ?? []).map((u) => ({
                value: u.id,
                label: `${u.fullName} (${u.email})`,
              }))}
            />
          </Col>

          <Col xs={24} sm={16} md={8}>
            <RangePicker
              style={{ width: '100%' }}
              format="DD/MM/YYYY"
              placeholder={['Từ ngày', 'Đến ngày']}
              value={dateRange}
              onChange={(range) => {
                setDateRange(range);
                setPage(1);
              }}
            />
          </Col>

          <Col xs={24} sm={8} md={4} style={{ textAlign: 'right' }}>
            <Button icon={<ReloadOutlined />} loading={isFetching} onClick={() => void refetch()}>
              Làm mới
            </Button>
          </Col>
        </Row>
      </Card>

      <Card
        title={
          <Space>
            <HistoryOutlined />
            <span>Nhật ký hệ thống (Lưu trữ an toàn — Chỉ xem)</span>
          </Space>
        }
      >
        <Table<AuditLogDto>
          rowKey="id"
          loading={isLoading}
          columns={columns}
          dataSource={data?.items ?? []}
          locale={{
            emptyText:
              action || userId || dateRange
                ? 'Không có bản ghi nhật ký nào khớp với bộ lọc đã chọn.'
                : 'Chưa có bản ghi nhật ký nào.',
          }}
          scroll={{ x: 1100 }}
          size="small"
          expandable={{
            expandedRowRender: (record) => (
              <pre
                style={{
                  margin: 0,
                  padding: 12,
                  background: '#fafafa',
                  borderRadius: 6,
                  fontSize: 12,
                  overflowX: 'auto',
                }}
              >
                {formatPayloadPreview(record.payloadJson)}
              </pre>
            ),
            rowExpandable: (record) => Boolean(record.payloadJson),
          }}
          pagination={{
            current: page,
            pageSize,
            total: data?.totalCount ?? 0,
            showSizeChanger: true,
            pageSizeOptions: [20, 50, 100],
            showTotal: (total, range) => `${range[0]}–${range[1]} / ${total} bản ghi`,
            onChange: (nextPage, nextSize) => {
              setPage(nextPage);
              setPageSize(nextSize);
            },
          }}
        />
      </Card>
    </Space>
  );
}
