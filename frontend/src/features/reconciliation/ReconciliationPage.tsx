import { useMemo, useState } from 'react';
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
  Select,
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
import { DirectionBadge } from '../../components/StatusBadge';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import { useAuth } from '../../context/AuthContext';
import type {
  InvoiceDirection,
  ReconciliationRunResponse,
  ReconciliationSessionListItemDto,
  ReconciliationSourceFormat,
} from '../../types';
import { DIRECTION_OPTIONS } from '../../utils/filterOptions';
import { formatDate, formatDateTimeVn } from '../../utils/format';
import {
  DEFAULT_UPLOAD_LIMITS,
  MAX_UPLOAD_REQUEST_MB,
  checkSelectedFiles,
  formatMegabytes,
} from '../../utils/uploadLimits';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';
import { MatchedResultTable, MismatchResultTable, MissingInternalResultTable } from './ReconciliationResultTables';

const { RangePicker } = DatePicker;
const { Dragger } = Upload;

const SOURCE_FORMAT_OPTIONS: { value: ReconciliationSourceFormat; label: string }[] = [
  { value: 'GDT_EXCEL', label: 'Excel CQT (.xlsx)' },
  { value: 'GDT_ZIP_XML', label: 'ZIP XML CQT' },
];

export function ReconciliationPage() {
  const queryClient = useQueryClient();
  const { canWrite } = useAuth();

  const [direction, setDirection] = useState<InvoiceDirection>('INPUT');
  const [period, setPeriod] = useState<[Dayjs | null, Dayjs | null]>([
    dayjs().startOf('month'),
    dayjs().endOf('month'),
  ]);
  const [fileList, setFileList] = useState<UploadFile[]>([]);
  const [activeSession, setActiveSession] = useState<ReconciliationRunResponse | null>(null);
  const [loadingSessionId, setLoadingSessionId] = useState<string | null>(null);
  const [sessionSearch, setSessionSearch] = useState('');
  const [sessionDirection, setSessionDirection] = useState<InvoiceDirection | undefined>(undefined);
  const [sessionSource, setSessionSource] = useState<ReconciliationSourceFormat | undefined>(undefined);
  const [sessionRange, setSessionRange] = useState<[Dayjs, Dayjs] | null>(null);

  const { data: sessions, isLoading: loadingSessions } = useQuery({
    queryKey: ['reconciliation-sessions'],
    queryFn: () => reconciliationApi.listSessions(),
  });

  const filteredSessions = useMemo(
    () =>
      (sessions ?? []).filter((r) => {
        const overlapsRange =
          sessionRange === null ||
          (!dayjs(r.periodTo).isBefore(sessionRange[0], 'day') && !dayjs(r.periodFrom).isAfter(sessionRange[1], 'day'));
        return (
          overlapsRange &&
          matchesOption(sessionDirection, r.direction) &&
          matchesOption(sessionSource, r.sourceFormat) &&
          matchesSearch(
            sessionSearch,
            formatDate(r.periodFrom),
            formatDate(r.periodTo),
            formatDateTimeVn(r.createdAt),
            dayjs(r.periodFrom).format('MM/YYYY'),
            dayjs(r.periodTo).format('MM/YYYY'),
          )
        );
      }),
    [sessions, sessionSearch, sessionDirection, sessionSource, sessionRange],
  );
  const isFilteringSessions =
    sessionSearch.trim().length > 0 ||
    sessionDirection !== undefined ||
    sessionSource !== undefined ||
    sessionRange !== null;

  const selectedFileSize = fileList[0]?.size ?? fileList[0]?.originFileObj?.size ?? 0;
  const fileTooLarge =
    fileList.length > 0 &&
    checkSelectedFiles([{ name: fileList[0].name, size: selectedFileSize }], DEFAULT_UPLOAD_LIMITS).exceedsRequestLimit;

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

  const sessionHistoryColumns: ColumnsType<ReconciliationSessionListItemDto> = [
    {
      title: 'Thời điểm đối chiếu',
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
      {!canWrite && (
        <Alert
          type="info"
          showIcon
          message="Bạn đang xem kết quả đối chiếu ở chế độ chỉ xem"
          description="Việc tải bảng kê và chạy đối chiếu với dữ liệu Tổng cục Thuế do Kế toán hoặc Quản trị viên thực hiện. Chọn một phiên trong phần lịch sử bên dưới để xem chi tiết."
        />
      )}

      {canWrite && (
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
                    <Radio.Button value="INPUT">Hóa đơn Đầu vào</Radio.Button>
                    <Radio.Button value="OUTPUT">Hóa đơn Đầu ra</Radio.Button>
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
              <p className="ant-upload-hint">{`Dung lượng tối đa ${MAX_UPLOAD_REQUEST_MB} MB cho mỗi tệp bảng kê hoặc gói ZIP.`}</p>
            </Dragger>

            {fileTooLarge && (
              <Alert
                type="error"
                showIcon
                message={`Tệp đã chọn (${formatMegabytes(selectedFileSize)}) vượt quá ${MAX_UPLOAD_REQUEST_MB} MB. Vui lòng xuất bảng kê theo kỳ ngắn hơn hoặc chia nhỏ gói ZIP.`}
              />
            )}

            <Button
              type="primary"
              size="large"
              icon={<AuditOutlined />}
              disabled={fileList.length === 0 || fileTooLarge || !period[0] || !period[1]}
              loading={runMutation.isPending}
              onClick={() => runMutation.mutate()}
            >
              Chạy đối chiếu CQT
            </Button>
          </Space>
        </Card>
      )}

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
                    <MatchedResultTable rows={activeSession.matched} />
                  ),
                },
                {
                  key: 'missingInInternal',
                  label: `Thiếu trong hệ thống (${activeSession.missingInInternal.length})`,
                  children: (
                    <MissingInternalResultTable rows={activeSession.missingInInternal} />
                  ),
                },
                {
                  key: 'missingOrMismatchInGdt',
                  label: `Lệch / Thiếu trên CQT (${activeSession.missingOrMismatchInGdt.length})`,
                  children: (
                    <MismatchResultTable rows={activeSession.missingOrMismatchInGdt} />
                  ),
                },
              ]}
            />
          </Space>
        </Card>
      )}

      <Card title="Lịch sử các phiên đối chiếu">
        <TableToolbar
          searchValue={sessionSearch}
          onSearchChange={setSessionSearch}
          searchPlaceholder="Tìm theo kỳ hoặc ngày đối chiếu (vd: 03/2026)"
          hasActiveFilters={sessionDirection !== undefined || sessionSource !== undefined || sessionRange !== null}
          onReset={() => {
            setSessionSearch('');
            setSessionDirection(undefined);
            setSessionSource(undefined);
            setSessionRange(null);
          }}
          shownCount={filteredSessions.length}
          totalCount={sessions?.length ?? 0}
          filters={
            <>
              <Select<InvoiceDirection>
                allowClear
                placeholder="Tất cả chiều hóa đơn"
                options={DIRECTION_OPTIONS}
                value={sessionDirection}
                onChange={setSessionDirection}
                style={{ width: 190 }}
              />
              <Select<ReconciliationSourceFormat>
                allowClear
                placeholder="Tất cả nguồn dữ liệu"
                options={SOURCE_FORMAT_OPTIONS}
                value={sessionSource}
                onChange={setSessionSource}
                style={{ width: 190 }}
              />
              <RangePicker
                format="DD/MM/YYYY"
                placeholder={['Kỳ từ ngày', 'Đến ngày']}
                value={sessionRange}
                onChange={(range) => setSessionRange(range && range[0] && range[1] ? [range[0], range[1]] : null)}
              />
            </>
          }
        />
        <Table<ReconciliationSessionListItemDto>
          rowKey="id"
          loading={loadingSessions}
          columns={sessionHistoryColumns}
          dataSource={filteredSessions}
          locale={{
            emptyText: filteredEmptyText(
              isFilteringSessions,
              canWrite
                ? 'Chưa có phiên đối chiếu nào. Hãy tải bảng kê từ cổng Tổng cục Thuế để bắt đầu.'
                : 'Chưa có phiên đối chiếu nào được thực hiện.',
            ),
          }}
          scroll={{ x: 850 }}
          size="small"
          pagination={{ pageSize: 10, showTotal: (total) => `Tổng ${total} phiên` }}
        />
      </Card>
    </Space>
  );
}
