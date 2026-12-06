import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AuditOutlined,
  CheckCircleOutlined,
  CloseCircleOutlined,
  ExclamationCircleOutlined,
  EyeOutlined,
  InboxOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  DatePicker,
  Radio,
  Row,
  Space,
  Statistic,
  Table,
  Tabs,
  Tag,
  Typography,
  Upload,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import type { UploadFile } from 'antd/es/upload';
import dayjs, { type Dayjs } from 'dayjs';
import { reconciliationApi } from '../../api/endpoints/reconciliation';
import { MaskedField } from '../../components/MaskedField';
import { AuditStatusBadge, DirectionBadge } from '../../components/StatusBadge';
import type {
  InvoiceDirection,
  ReconciliationMatchedItemDto,
  ReconciliationMismatchItemDto,
  ReconciliationMissingInternalItemDto,
  ReconciliationRunResponse,
  ReconciliationSessionListItemDto,
} from '../../types';
import { translateReconciliationMismatch } from '../../utils/auditMessageTranslator';
import { formatCurrency, formatDate, formatDateTimeVn } from '../../utils/format';

const { RangePicker } = DatePicker;
const { Dragger } = Upload;

function getMismatchReasonTag(reasonCode: string): { color: string; label: string } {
  switch (reasonCode) {
    case 'STATUS_MISMATCH_GDT_CANCELLED':
      return { color: 'error', label: 'Đã bị hủy trên CQT' };
    case 'STATUS_MISMATCH_GDT_REPLACED':
      return { color: 'error', label: 'Đã bị thay thế trên CQT' };
    case 'AMOUNT_MISMATCH':
      return { color: 'error', label: 'Lệch số tiền' };
    default:
      return { color: 'warning', label: 'Thiếu trên CQT' };
  }
}

export function ReconciliationPage() {
  const queryClient = useQueryClient();

  const [direction, setDirection] = useState<InvoiceDirection>('INPUT');
  const [period, setPeriod] = useState<[Dayjs | null, Dayjs | null]>([
    dayjs().startOf('month'),
    dayjs().endOf('month'),
  ]);
  const [fileList, setFileList] = useState<UploadFile[]>([]);
  const [activeSession, setActiveSession] = useState<ReconciliationRunResponse | null>(null);
  const [loadingSessionId, setLoadingSessionId] = useState<string | null>(null);

  const { data: sessions, isLoading: loadingSessions } = useQuery({
    queryKey: ['reconciliation-sessions'],
    queryFn: () => reconciliationApi.listSessions(),
  });

  const runMutation = useMutation({
    mutationFn: async () => {
      const file = fileList[0]?.originFileObj;
      if (!file) {
        throw new Error('Vui lòng chọn tệp bảng kê .xlsx hoặc gói .zip từ cổng Tổng cục Thuế.');
      }
      if (!period[0] || !period[1]) {
        throw new Error('Vui lòng chọn kỳ đối chiếu (Từ ngày - Đến ngày).');
      }

      return reconciliationApi.run({
        file,
        direction,
        periodFrom: period[0].format('YYYY-MM-DD'),
        periodTo: period[1].format('YYYY-MM-DD'),
      });
    },
    onSuccess: (data) => {
      setActiveSession(data);
      setFileList([]);
      void queryClient.invalidateQueries({ queryKey: ['reconciliation-sessions'] });
      message.success('Đã hoàn tất đối chiếu với dữ liệu Tổng cục Thuế.');
    },
  });

  const handleLoadSession = async (sessionId: string) => {
    setLoadingSessionId(sessionId);
    try {
      const detail = await reconciliationApi.getSession(sessionId);
      setActiveSession(detail);
    } finally {
      setLoadingSessionId(null);
    }
  };

  const matchedColumns: ColumnsType<ReconciliationMatchedItemDto> = [
    {
      title: 'Ký hiệu / Số HĐ',
      key: 'key',
      render: (_, r) => (
        <Link to={`/invoices/${r.internalInvoiceId}`}>
          <Typography.Text strong style={{ color: '#1677ff' }}>
            {r.templateCode}
            {r.serialCode} — {r.invoiceNumber}
          </Typography.Text>
        </Link>
      ),
    },
    { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string) => formatDate(d) },
    {
      title: 'MST người bán',
      dataIndex: 'sellerTaxCode',
      key: 'sellerTaxCode',
      render: (v: string) => <MaskedField value={v} />,
    },
    { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName' },
    {
      title: 'Tổng tiền nội bộ',
      dataIndex: 'internalTotalAmount',
      key: 'internalTotalAmount',
      align: 'right',
      render: (v: number) => formatCurrency(v),
    },
    {
      title: 'Tổng tiền CQT',
      dataIndex: 'gdtTotalAmount',
      key: 'gdtTotalAmount',
      align: 'right',
      render: (v: number) => formatCurrency(v),
    },
    {
      title: 'Kiểm toán',
      dataIndex: 'auditStatus',
      key: 'auditStatus',
      render: (s) => <AuditStatusBadge status={s} />,
    },
  ];

  const missingInternalColumns: ColumnsType<ReconciliationMissingInternalItemDto> = [
    {
      title: 'Ký hiệu / Số HĐ (CQT)',
      key: 'key',
      render: (_, r) => (
        <Typography.Text strong>
          {r.templateCode}
          {r.serialCode} — {r.invoiceNumber}
        </Typography.Text>
      ),
    },
    { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string | null) => formatDate(d) },
    {
      title: 'MST người bán',
      dataIndex: 'sellerTaxCode',
      key: 'sellerTaxCode',
      render: (v: string) => <MaskedField value={v} />,
    },
    { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName', render: (v: string | null) => v || '—' },
    {
      title: 'Tiền chưa thuế',
      dataIndex: 'gdtTotalBeforeTax',
      key: 'gdtTotalBeforeTax',
      align: 'right',
      render: (v: number) => formatCurrency(v),
    },
    {
      title: 'Thuế GTGT',
      dataIndex: 'gdtTotalVat',
      key: 'gdtTotalVat',
      align: 'right',
      render: (v: number) => formatCurrency(v),
    },
    {
      title: 'Tổng thanh toán CQT',
      dataIndex: 'gdtTotalAmount',
      key: 'gdtTotalAmount',
      align: 'right',
      render: (v: number) => <Typography.Text strong>{formatCurrency(v)}</Typography.Text>,
    },
    {
      title: 'Trạng thái CQT',
      dataIndex: 'gdtStatus',
      key: 'gdtStatus',
      render: (v: string | null) => (v ? <Tag color="orange">{v}</Tag> : '—'),
    },
  ];

  const mismatchColumns: ColumnsType<ReconciliationMismatchItemDto> = [
    {
      title: 'Ký hiệu / Số HĐ',
      key: 'key',
      render: (_, r) => (
        <Link to={`/invoices/${r.internalInvoiceId}`}>
          <Typography.Text strong style={{ color: '#1677ff' }}>
            {r.templateCode}
            {r.serialCode} — {r.invoiceNumber}
          </Typography.Text>
        </Link>
      ),
    },
    { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string) => formatDate(d) },
    {
      title: 'MST người bán',
      dataIndex: 'sellerTaxCode',
      key: 'sellerTaxCode',
      render: (v: string) => <MaskedField value={v} />,
    },
    { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName' },
    {
      title: 'Tổng tiền nội bộ',
      dataIndex: 'internalTotalAmount',
      key: 'internalTotalAmount',
      align: 'right',
      render: (v: number) => formatCurrency(v),
    },
    {
      title: 'Tổng tiền CQT',
      dataIndex: 'gdtTotalAmount',
      key: 'gdtTotalAmount',
      align: 'right',
      render: (v: number | null) => (v === null ? <Tag color="red">Không có trên CQT</Tag> : formatCurrency(v)),
    },
    {
      title: 'Nguyên nhân sai lệch',
      key: 'reason',
      render: (_, r) => {
        const badge = getMismatchReasonTag(r.reasonCode);
        const isStatusMismatch =
          r.reasonCode === 'STATUS_MISMATCH_GDT_CANCELLED' ||
          r.reasonCode === 'STATUS_MISMATCH_GDT_REPLACED';
        return (
          <Space direction="vertical" size={2}>
            <Space size={4} wrap>
              <Tag color={badge.color}>{badge.label}</Tag>
              {r.gdtStatus && (
                <Tag color={isStatusMismatch ? 'red' : 'default'}>CQT: {r.gdtStatus}</Tag>
              )}
            </Space>
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {translateReconciliationMismatch(r)}
            </Typography.Text>
          </Space>
        );
      },
    },
  ];

  const sessionHistoryColumns: ColumnsType<ReconciliationSessionListItemDto> = [
    {
      title: 'Thời điểm chạy (UTC+7)',
      dataIndex: 'createdAt',
      key: 'createdAt',
      render: (ts: string) => formatDateTimeVn(ts),
    },
    {
      title: 'Nguồn dữ liệu',
      dataIndex: 'sourceFormat',
      key: 'sourceFormat',
      render: (f: ReconciliationSessionListItemDto['sourceFormat']) => (
        <Tag color={f === 'GDT_EXCEL' ? 'green' : 'blue'}>{f === 'GDT_EXCEL' ? 'Excel CQT (.xlsx)' : 'ZIP XML CQT'}</Tag>
      ),
    },
    {
      title: 'Chiều',
      dataIndex: 'direction',
      key: 'direction',
      render: (d: InvoiceDirection) => <DirectionBadge direction={d} />,
    },
    {
      title: 'Kỳ đối chiếu',
      key: 'period',
      render: (_, r) => `${formatDate(r.periodFrom)} — ${formatDate(r.periodTo)}`,
    },
    {
      title: 'Khớp / Thiếu nội bộ / Lệch CQT',
      key: 'counts',
      render: (_, r) => (
        <Space size={4}>
          <Tag color="success">{r.summary.matchedCount} khớp</Tag>
          <Tag color="warning">{r.summary.missingInInternalCount} thiếu nội bộ</Tag>
          <Tag color="error">{r.summary.missingOrMismatchInGdtCount} lệch/thiếu CQT</Tag>
        </Space>
      ),
    },
    {
      title: 'Thao tác',
      key: 'action',
      width: 120,
      render: (_, r) => (
        <Button
          type="link"
          size="small"
          icon={<EyeOutlined />}
          loading={loadingSessionId === r.id}
          onClick={() => void handleLoadSession(r.id)}
        >
          Xem kết quả
        </Button>
      ),
    },
  ];

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card title="Đối chiếu Cuối kỳ với Dữ liệu Tổng cục Thuế (hoadondientu.gdt.gov.vn)">
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          <Alert
            type="info"
            showIcon
            message="Hỗ trợ cả tệp bảng kê Excel (.xlsx) xuất từ cổng hoadondientu.gdt.gov.vn và gói nén .zip chứa nhiều tệp XML."
          />

          <Row gutter={[16, 16]} align="middle">
            <Col xs={24} md={10}>
              <Space direction="vertical" size={4}>
                <Typography.Text strong>Chiều hóa đơn đối chiếu</Typography.Text>
                <Radio.Group
                  value={direction}
                  onChange={(e) => setDirection(e.target.value as InvoiceDirection)}
                  optionType="button"
                  buttonStyle="solid"
                >
                  <Radio.Button value="INPUT">Hóa đơn Đầu vào (INPUT)</Radio.Button>
                  <Radio.Button value="OUTPUT">Hóa đơn Đầu ra (OUTPUT)</Radio.Button>
                </Radio.Group>
              </Space>
            </Col>
            <Col xs={24} md={14}>
              <Space direction="vertical" size={4} style={{ width: '100%' }}>
                <Typography.Text strong>Kỳ đối chiếu (Ngày lập hóa đơn)</Typography.Text>
                <RangePicker
                  format="DD/MM/YYYY"
                  value={period}
                  onChange={(range) => setPeriod(range ?? [null, null])}
                  style={{ width: '100%', maxWidth: 360 }}
                />
              </Space>
            </Col>
          </Row>

          <Dragger
            accept=".xlsx,.zip"
            maxCount={1}
            fileList={fileList}
            beforeUpload={() => false}
            onChange={({ fileList: next }) => setFileList(next.slice(-1))}
            onRemove={() => setFileList([])}
          >
            <p className="ant-upload-drag-icon">
              <InboxOutlined />
            </p>
            <p className="ant-upload-text">Kéo thả tệp .xlsx hoặc .zip từ cổng Tổng cục Thuế vào đây</p>
            <p className="ant-upload-hint">Hệ thống đối chiếu 1-1 theo (MST người bán, Mẫu số, Ký hiệu, Số HĐ) và Tổng tiền.</p>
          </Dragger>

          <Button
            type="primary"
            size="large"
            icon={<AuditOutlined />}
            disabled={fileList.length === 0 || !period[0] || !period[1]}
            loading={runMutation.isPending}
            onClick={() => runMutation.mutate()}
          >
            Chạy đối chiếu CQT
          </Button>
        </Space>
      </Card>

      {activeSession && (
        <Card
          title={
            <Space wrap>
              <span>
                Kết quả phiên đối chiếu ({formatDate(activeSession.periodFrom)} — {formatDate(activeSession.periodTo)})
              </span>
              <DirectionBadge direction={activeSession.direction} />
              <Tag color="blue">
                {activeSession.sourceFormat === 'GDT_EXCEL' ? 'Excel CQT (.xlsx)' : 'ZIP XML CQT'}
              </Tag>
            </Space>
          }
          extra={
            <Typography.Text type="secondary">
              Thực hiện lúc: {formatDateTimeVn(activeSession.createdAt)}
            </Typography.Text>
          }
        >
          <Space direction="vertical" size="middle" style={{ width: '100%' }}>
            <Row gutter={16}>
              <Col xs={12} sm={8} md={4}>
                <Statistic title="Tổng trên CQT" value={activeSession.summary.gdtTotalCount} />
              </Col>
              <Col xs={12} sm={8} md={5}>
                <Statistic title="Tổng nội bộ" value={activeSession.summary.internalTotalCount} />
              </Col>
              <Col xs={12} sm={8} md={5}>
                <Statistic
                  title="Khớp hoàn toàn"
                  value={activeSession.summary.matchedCount}
                  valueStyle={{ color: '#3f8600' }}
                  prefix={<CheckCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={12} md={5}>
                <Statistic
                  title="Thiếu trong hệ thống"
                  value={activeSession.summary.missingInInternalCount}
                  valueStyle={{ color: '#d48806' }}
                  prefix={<ExclamationCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={12} md={5}>
                <Statistic
                  title="Lệch / Thiếu trên CQT"
                  value={activeSession.summary.missingOrMismatchInGdtCount}
                  valueStyle={{ color: '#cf1322' }}
                  prefix={<CloseCircleOutlined />}
                />
              </Col>
            </Row>

            <Tabs
              defaultActiveKey="matched"
              items={[
                {
                  key: 'matched',
                  label: `Khớp (${activeSession.matched.length})`,
                  children: (
                    <Table<ReconciliationMatchedItemDto>
                      rowKey="internalInvoiceId"
                      columns={matchedColumns}
                      dataSource={activeSession.matched}
                      scroll={{ x: 900 }}
                      size="small"
                    />
                  ),
                },
                {
                  key: 'missingInInternal',
                  label: `Thiếu trong hệ thống (${activeSession.missingInInternal.length})`,
                  children: (
                    <Table<ReconciliationMissingInternalItemDto>
                      rowKey={(r, idx) => `${r.sellerTaxCode}-${r.serialCode}-${r.invoiceNumber}-${idx}`}
                      columns={missingInternalColumns}
                      dataSource={activeSession.missingInInternal}
                      scroll={{ x: 960 }}
                      size="small"
                    />
                  ),
                },
                {
                  key: 'missingOrMismatchInGdt',
                  label: `Lệch / Thiếu trên CQT (${activeSession.missingOrMismatchInGdt.length})`,
                  children: (
                    <Table<ReconciliationMismatchItemDto>
                      rowKey="internalInvoiceId"
                      columns={mismatchColumns}
                      dataSource={activeSession.missingOrMismatchInGdt}
                      scroll={{ x: 960 }}
                      size="small"
                    />
                  ),
                },
              ]}
            />
          </Space>
        </Card>
      )}

      <Card title="Lịch sử các phiên đối chiếu">
        <Table<ReconciliationSessionListItemDto>
          rowKey="id"
          loading={loadingSessions}
          columns={sessionHistoryColumns}
          dataSource={sessions ?? []}
          scroll={{ x: 850 }}
          size="small"
          pagination={{ pageSize: 10 }}
        />
      </Card>
    </Space>
  );
}
