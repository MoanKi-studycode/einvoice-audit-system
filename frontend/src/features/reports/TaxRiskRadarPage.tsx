import { useMemo } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { RadarChartOutlined, ReloadOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Checkbox,
  Col,
  DatePicker,
  Empty,
  Row,
  Select,
  Space,
  Statistic,
  Table,
  Tag,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import dayjs from 'dayjs';
import { reportsApi } from '../../api/endpoints/reports';
import { MaskedField } from '../../components/MaskedField';
import { DirectionBadge, LifecycleStatusBadge } from '../../components/StatusBadge';
import type {
  InvoiceDirection,
  LegalBasisDto,
  NumberRangeDto,
  RiskFindingDto,
  RiskInvoiceDto,
  RiskRuleCode,
  RiskSeverity,
  RiskThresholdsDto,
  TaxRiskRadarQuery,
} from '../../types';
import { formatCurrency, formatDate, formatNumber } from '../../utils/format';
import {
  RISK_RULE_LABELS,
  RISK_SEVERITY_COLORS,
  RISK_SEVERITY_LABELS,
  UNEVALUATED_REASON_LABELS,
  isRiskRuleCode,
  isRiskSeverity,
} from './taxRiskLabels';

const { RangePicker } = DatePicker;

const DEFAULT_PAGE_SIZE = 20;
const PAGE_SIZE_OPTIONS = [10, 20, 50, 100];
const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;

const DIRECTION_OPTIONS: { value: InvoiceDirection; label: string }[] = [
  { value: 'INPUT', label: 'Hóa đơn Đầu vào' },
  { value: 'OUTPUT', label: 'Hóa đơn Đầu ra' },
];
const SEVERITY_OPTIONS = (Object.keys(RISK_SEVERITY_LABELS) as RiskSeverity[]).map((value) => ({
  value,
  label: RISK_SEVERITY_LABELS[value],
}));
const RULE_OPTIONS = (Object.keys(RISK_RULE_LABELS) as RiskRuleCode[]).map((value) => ({
  value,
  label: RISK_RULE_LABELS[value],
}));

function readDate(value: string | null, fallback: string): string {
  return value && ISO_DATE.test(value) && dayjs(value).format('YYYY-MM-DD') === value ? value : fallback;
}

function readPositiveInt(value: string | null, fallback: number): number {
  const parsed = Number(value);
  return Number.isSafeInteger(parsed) && parsed > 0 && parsed <= 2_147_483_647 ? parsed : fallback;
}

function readQuery(params: URLSearchParams): TaxRiskRadarQuery & { page: number; pageSize: number } {
  const direction = params.get('direction');
  const severity = params.get('severity');
  const ruleCode = params.get('ruleCode');
  const pageSize = readPositiveInt(params.get('pageSize'), DEFAULT_PAGE_SIZE);
  return {
    fromDate: readDate(params.get('fromDate'), dayjs().subtract(11, 'month').startOf('month').format('YYYY-MM-DD')),
    toDate: readDate(params.get('toDate'), dayjs().format('YYYY-MM-DD')),
    direction: direction === 'INPUT' || direction === 'OUTPUT' ? direction : undefined,
    severity: isRiskSeverity(severity) ? severity : undefined,
    ruleCode: isRiskRuleCode(ruleCode) ? ruleCode : undefined,
    includeInputNumberGaps: params.get('includeInputNumberGaps') === 'true',
    page: readPositiveInt(params.get('page'), 1),
    pageSize: PAGE_SIZE_OPTIONS.includes(pageSize) ? pageSize : DEFAULT_PAGE_SIZE,
  };
}

function isDeletedGroup(finding: RiskFindingDto): boolean {
  return finding.metrics.numberState === 'SOFT_DELETED';
}

function InvoiceLink({ invoice, isDeleted }: { invoice: RiskInvoiceDto; isDeleted: boolean }) {
  const label = `${invoice.templateCode}${invoice.serialCode} — ${invoice.invoiceNumber}`;
  return isDeleted ? <Typography.Text type="secondary">{label}</Typography.Text> : <Link to={`/invoices/${invoice.id}`}>{label}</Link>;
}

function LegalBasisList({ bases }: { bases: LegalBasisDto[] }) {
  if (bases.length === 0) {
    return <Typography.Text type="secondary">Tiêu chí rà soát của hệ thống, không phải quy định pháp luật</Typography.Text>;
  }

  return (
    <Space direction="vertical" size={4}>
      {bases.map((basis) => (
        <div key={`${basis.document}-${basis.provision}`}>
          <Typography.Link href={basis.sourceUrl} target="_blank" rel="noreferrer">
            {basis.provision}, {basis.document}
          </Typography.Link>
          <br />
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            Hiệu lực từ {formatDate(basis.effectiveFrom)}
            {basis.effectiveTo ? ` đến ${formatDate(basis.effectiveTo)}` : ''}
          </Typography.Text>
        </div>
      ))}
    </Space>
  );
}

function FindingDetails({ finding }: { finding: RiskFindingDto }) {
  const isDeleted = isDeletedGroup(finding);
  const invoiceColumns: ColumnsType<RiskInvoiceDto> = [
    {
      title: 'Hóa đơn',
      key: 'invoice',
      render: (_, invoice) => <InvoiceLink invoice={invoice} isDeleted={isDeleted} />,
    },
    { title: 'Chiều', dataIndex: 'direction', key: 'direction', render: (value: InvoiceDirection) => <DirectionBadge direction={value} /> },
    { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (value: string) => formatDate(value) },
    {
      title: 'Người bán',
      key: 'seller',
      render: (_, invoice) => (
        <Space direction="vertical" size={0}>
          <Typography.Text>{invoice.sellerName}</Typography.Text>
          <MaskedField value={invoice.sellerTaxCode} />
        </Space>
      ),
    },
    {
      title: 'Tổng tiền (VND)',
      dataIndex: 'totalAmountVnd',
      key: 'totalAmountVnd',
      align: 'right',
      render: (value: number | null) => (value === null ? 'Chưa quy đổi được' : formatCurrency(value)),
    },
    {
      title: 'Vòng đời',
      dataIndex: 'lifecycleStatus',
      key: 'lifecycleStatus',
      render: (value: RiskInvoiceDto['lifecycleStatus']) => <LifecycleStatusBadge status={value} />,
    },
  ];
  const rangeColumns: ColumnsType<NumberRangeDto> = [
    { title: 'Từ số', dataIndex: 'from', key: 'from', render: (value: number) => String(value).padStart(8, '0') },
    { title: 'Đến số', dataIndex: 'to', key: 'to', render: (value: number) => String(value).padStart(8, '0') },
    { title: 'Số lượng', dataIndex: 'count', key: 'count', align: 'right', render: (value: number) => formatNumber(value) },
  ];

  return (
    <Space direction="vertical" style={{ width: '100%' }}>
      {finding.numberRanges.length > 0 && (
        <Table<NumberRangeDto>
          rowKey="from"
          size="small"
          columns={rangeColumns}
          dataSource={finding.numberRanges}
          pagination={{ pageSize: 10, hideOnSinglePage: true, showSizeChanger: false }}
          style={{ maxWidth: 480 }}
        />
      )}
      {finding.metrics.numberState === 'MISSING' && (
        <Typography.Text type="secondary">Hai hóa đơn nằm ngay trước khoảng đầu tiên và ngay sau khoảng cuối cùng:</Typography.Text>
      )}
      <Table<RiskInvoiceDto>
        rowKey="id"
        size="small"
        columns={invoiceColumns}
        dataSource={finding.invoices}
        scroll={{ x: 800 }}
        pagination={{ pageSize: 10, hideOnSinglePage: true, showSizeChanger: false }}
      />
    </Space>
  );
}

function ThresholdSummary({ thresholds, priceSpikeThresholdPct }: { thresholds: RiskThresholdsDto; priceSpikeThresholdPct: number }) {
  const parts = [
    `tiền mặt ${formatCurrency(thresholds.cashlessThresholdVnd)}`,
    `biến động giá ${formatNumber(priceSpikeThresholdPct)}%`,
    `thay thế/điều chỉnh ${formatNumber(thresholds.replacedAdjustedRatioThresholdPct)}%`,
    `ký ngoài giờ ${formatNumber(thresholds.offHoursRatioThresholdPct)}%`,
    `giờ làm việc ${thresholds.officeHoursStart.slice(0, 5)}–${thresholds.officeHoursEnd.slice(0, 5)}, ${
      thresholds.workingWeek === 'MON_FRI' ? 'thứ Hai đến thứ Sáu' : 'thứ Hai đến thứ Bảy'
    }`,
    `${thresholds.publicHolidays.length} ngày nghỉ lễ đã khai báo`,
  ];
  return <Typography.Text type="secondary">Ngưỡng đang áp dụng: {parts.join('; ')}.</Typography.Text>;
}

const findingColumns: ColumnsType<RiskFindingDto> = [
  {
    title: 'Mức độ',
    dataIndex: 'severity',
    key: 'severity',
    width: 120,
    render: (value: RiskSeverity) => <Tag color={RISK_SEVERITY_COLORS[value]}>{RISK_SEVERITY_LABELS[value]}</Tag>,
  },
  {
    title: 'Nội dung cần rà soát',
    key: 'message',
    render: (_, finding) => (
      <Space direction="vertical" size={2}>
        <Typography.Text strong>{RISK_RULE_LABELS[finding.ruleCode]}</Typography.Text>
        <Typography.Text>{finding.message}</Typography.Text>
      </Space>
    ),
  },
  {
    title: 'Căn cứ',
    dataIndex: 'legalBases',
    key: 'legalBases',
    width: 300,
    render: (bases: LegalBasisDto[]) => <LegalBasisList bases={bases} />,
  },
  {
    title: 'Hóa đơn',
    key: 'invoices',
    width: 200,
    render: (_, finding) =>
      finding.invoices.length === 1 && finding.invoices[0] ? (
        <InvoiceLink invoice={finding.invoices[0]} isDeleted={isDeletedGroup(finding)} />
      ) : (
        <Typography.Text>{formatNumber(finding.invoices.length)} hóa đơn, mở rộng để xem</Typography.Text>
      ),
  },
];

export function TaxRiskRadarPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const query = useMemo(() => readQuery(searchParams), [searchParams]);
  const { data, isLoading, isFetching, isError, refetch } = useQuery({
    queryKey: ['tax-risk-radar', query],
    queryFn: () => reportsApi.getTaxRiskRadar(query),
    placeholderData: keepPreviousData,
  });

  const updateParams = (changes: Record<string, string | undefined>) => {
    setSearchParams((previous) => {
      const next = new URLSearchParams(previous);
      next.delete('page');
      Object.entries(changes).forEach(([key, value]) => {
        if (value === undefined) {
          next.delete(key);
        } else {
          next.set(key, value);
        }
      });
      return next;
    });
  };

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Alert
        type="info"
        showIcon
        message="Công cụ hỗ trợ rà soát, đối chiếu. Kết quả không phải kết luận vi phạm và không thay thế tư vấn pháp lý hoặc tư vấn thuế."
      />

      <Card
        title={
          <Space>
            <RadarChartOutlined />
            <span>Radar rủi ro thuế</span>
          </Space>
        }
        extra={
          <Button icon={<ReloadOutlined />} loading={isFetching} onClick={() => void refetch()}>
            Làm mới
          </Button>
        }
      >
        <Space wrap>
          <RangePicker
            allowClear={false}
            format="DD/MM/YYYY"
            value={[dayjs(query.fromDate), dayjs(query.toDate)]}
            onChange={(range) => {
              if (range?.[0] && range[1]) {
                updateParams({ fromDate: range[0].format('YYYY-MM-DD'), toDate: range[1].format('YYYY-MM-DD') });
              }
            }}
          />
          <Select<InvoiceDirection>
            allowClear
            placeholder="Mọi chiều hóa đơn"
            options={DIRECTION_OPTIONS}
            value={query.direction}
            onChange={(value?: InvoiceDirection) => updateParams({ direction: value })}
            style={{ width: 180 }}
          />
          <Select<RiskSeverity>
            allowClear
            placeholder="Mọi mức độ"
            options={SEVERITY_OPTIONS}
            value={query.severity}
            onChange={(value?: RiskSeverity) => updateParams({ severity: value })}
            style={{ width: 150 }}
          />
          <Select<RiskRuleCode>
            allowClear
            placeholder="Mọi tiêu chí"
            options={RULE_OPTIONS}
            value={query.ruleCode}
            onChange={(value?: RiskRuleCode) => updateParams({ ruleCode: value })}
            popupMatchSelectWidth={false}
            style={{ width: 340 }}
          />
          <Checkbox
            checked={query.includeInputNumberGaps}
            onChange={(event) => updateParams({ includeInputNumberGaps: event.target.checked ? 'true' : undefined })}
          >
            Xét cả dải số hóa đơn đầu vào
          </Checkbox>
        </Space>
      </Card>

      {isError && (
        <Alert
          type="error"
          showIcon
          message="Không tải được kết quả rà soát."
          action={<Button onClick={() => void refetch()}>Thử lại</Button>}
        />
      )}

      <Row gutter={[16, 16]}>
        <Col xs={24} sm={12} xl={6}>
          <Card loading={isLoading}>
            <Statistic title="Tổng cảnh báo cần rà soát" value={data ? formatNumber(data.kpis.totalFindings) : '—'} />
          </Card>
        </Col>
        <Col xs={24} sm={12} xl={6}>
          <Card loading={isLoading}>
            <Statistic title="Tổng giá trị cần rà soát" value={data ? formatCurrency(data.kpis.reviewAmountVnd) : '—'} />
          </Card>
        </Col>
        <Col xs={24} sm={12} xl={6}>
          <Card loading={isLoading}>
            <Statistic
              title="Thời điểm ký và ngưỡng tiền mặt"
              value={data ? formatNumber(data.kpis.signingAndCashlessCount) : '—'}
            />
          </Card>
        </Col>
        <Col xs={24} sm={12} xl={6}>
          <Card loading={isLoading}>
            <Statistic title="Nhóm nghi tách hóa đơn" value={data ? formatNumber(data.kpis.splitGroupCount) : '—'} />
          </Card>
        </Col>
      </Row>

      {data && data.unevaluated.length > 0 && (
        <Alert
          type="warning"
          showIcon
          message="Một số hóa đơn trong kỳ chưa đánh giá được đầy đủ"
          description={
            <ul style={{ margin: 0, paddingLeft: 20 }}>
              {data.unevaluated.map((group) => (
                <li key={group.reason}>
                  {formatNumber(group.invoiceCount)} hóa đơn {UNEVALUATED_REASON_LABELS[group.reason]}.
                </li>
              ))}
            </ul>
          }
        />
      )}

      <Card
        title="Danh sách cần rà soát"
        extra={data && <Typography.Text type="secondary">Kỳ {formatDate(data.fromDate)} – {formatDate(data.toDate)}</Typography.Text>}
      >
        <Table<RiskFindingDto>
          rowKey="key"
          columns={findingColumns}
          dataSource={data?.items ?? []}
          loading={isFetching}
          scroll={{ x: 1000 }}
          expandable={{ expandedRowRender: (finding) => <FindingDetails finding={finding} /> }}
          locale={{ emptyText: <Empty description={isError ? 'Chưa có dữ liệu' : 'Không có cảnh báo nào khớp bộ lọc'} /> }}
          pagination={{
            current: query.page,
            pageSize: query.pageSize,
            total: data?.totalCount ?? 0,
            showSizeChanger: true,
            pageSizeOptions: PAGE_SIZE_OPTIONS,
            showTotal: (total) => `Tổng ${total} cảnh báo`,
            onChange: (page, pageSize) =>
              updateParams({ page: pageSize === query.pageSize ? String(page) : undefined, pageSize: String(pageSize) }),
          }}
          footer={() =>
            data && <ThresholdSummary thresholds={data.thresholds} priceSpikeThresholdPct={data.priceSpikeThresholdPct} />
          }
        />
      </Card>
    </Space>
  );
}
