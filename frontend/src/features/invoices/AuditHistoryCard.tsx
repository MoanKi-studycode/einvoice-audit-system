import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { HistoryOutlined } from '@ant-design/icons';
import { Alert, Button, Collapse, Empty, Space, Spin, Table, Tag, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { invoicesApi } from '../../api/endpoints/invoices';
import { AuditCheckStatusBadge, getAuditCheckLabel } from '../../components/StatusBadge';
import type { AuditHistoryCheckDto, AuditRunDto } from '../../types';
import { translateAuditCheckMessage } from '../../utils/auditMessageTranslator';
import { formatDateTimeVn } from '../../utils/format';

interface AuditHistoryCardProps {
  invoiceId: string;
}

const historyColumns: ColumnsType<AuditHistoryCheckDto> = [
  {
    title: 'Hạng mục kiểm tra',
    dataIndex: 'checkCode',
    key: 'checkCode',
    width: 220,
    render: (code: AuditHistoryCheckDto['checkCode']) => getAuditCheckLabel(code),
  },
  {
    title: 'Kết quả',
    dataIndex: 'status',
    key: 'status',
    width: 160,
    render: (status: AuditHistoryCheckDto['status']) => <AuditCheckStatusBadge status={status} />,
  },
  {
    title: 'Nội dung',
    key: 'message',
    render: (_: unknown, check: AuditHistoryCheckDto) => translateAuditCheckMessage(check),
  },
  {
    title: 'Trạng thái bản ghi',
    key: 'state',
    width: 210,
    render: (_: unknown, check: AuditHistoryCheckDto) =>
      check.isCurrent ? (
        <Tag color="green">Đang hiệu lực</Tag>
      ) : (
        <Space direction="vertical" size={0}>
          <Tag>Đã thay thế</Tag>
          {check.supersededAt && (
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {formatDateTimeVn(check.supersededAt)}
            </Typography.Text>
          )}
        </Space>
      ),
  },
];

function renderRunLabel(run: AuditRunDto) {
  return (
    <Space wrap>
      <Typography.Text strong>Lượt kiểm tra #{run.runNo}</Typography.Text>
      <Typography.Text type="secondary">{formatDateTimeVn(run.checkedAt)}</Typography.Text>
      <Typography.Text type="secondary">({run.checks.length} hạng mục)</Typography.Text>
      {run.containsCurrentChecks ? <Tag color="green">Hiện hành</Tag> : <Tag>Lịch sử</Tag>}
    </Space>
  );
}

export function AuditHistoryCard({ invoiceId }: AuditHistoryCardProps) {
  const [expanded, setExpanded] = useState(false);

  const { data, isLoading, isError, refetch } = useQuery({
    queryKey: ['invoice-audit-history', invoiceId],
    queryFn: () => invoicesApi.getAuditHistory(invoiceId),
    enabled: expanded,
  });

  const panelBody = isLoading ? (
    <div style={{ padding: 24, textAlign: 'center' }}>
      <Spin />
    </div>
  ) : isError ? (
    <Alert
      type="error"
      showIcon
      message="Không tải được lịch sử hậu kiểm."
      action={
        <Button size="small" onClick={() => void refetch()}>
          Thử lại
        </Button>
      }
    />
  ) : !data || data.runs.length === 0 ? (
    <Empty description="Hóa đơn chưa có lượt kiểm tra nào." />
  ) : (
    <Collapse
      size="small"
      defaultActiveKey={data.runs.filter((run) => run.containsCurrentChecks).map((run) => String(run.runNo))}
      items={data.runs.map((run) => ({
        key: String(run.runNo),
        label: renderRunLabel(run),
        children: (
          <Table<AuditHistoryCheckDto>
            rowKey="id"
            columns={historyColumns}
            dataSource={run.checks}
            pagination={false}
            size="small"
            scroll={{ x: 820 }}
          />
        ),
      }))}
    />
  );

  return (
    <Collapse
      onChange={(keys) => setExpanded(keys.length > 0)}
      items={[
        {
          key: 'audit-history',
          label: (
            <Space>
              <HistoryOutlined />
              <span>Lịch sử hậu kiểm (các lượt kiểm tra trước được lưu lại, không bị xóa)</span>
            </Space>
          ),
          children: panelBody,
        },
      ]}
    />
  );
}
