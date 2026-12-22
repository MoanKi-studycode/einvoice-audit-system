import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { CalculatorOutlined, CheckCircleOutlined, ReloadOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  Descriptions,
  InputNumber,
  Row,
  Segmented,
  Select,
  Space,
  Statistic,
  Table,
  Tabs,
  Tag,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import dayjs from 'dayjs';
import { reportsApi } from '../../api/endpoints/reports';
import { MaskedField } from '../../components/MaskedField';
import { AuditStatusBadge, DirectionBadge } from '../../components/StatusBadge';
import { useAuth } from '../../context/AuthContext';
import { PaymentConfirmationModal } from '../invoices/PaymentConfirmationModal';
import { PAYMENT_CONFIRMATION_LABELS } from '../invoices/paymentConfirmationLabels';
import type {
  VatEstimateGroup,
  VatEstimateInvoiceDto,
  VatEstimateQuery,
  VatEstimateReason,
  VatEstimateResponse,
  VatPeriodType,
} from '../../types';
import { formatCurrency, formatDate } from '../../utils/format';

const PAGE_SIZE_OPTIONS = [10, 20, 50, 100];

const PERIOD_TYPE_OPTIONS: { value: VatPeriodType; label: string }[] = [
  { value: 'MONTH', label: 'Tháng' },
  { value: 'QUARTER', label: 'Quý' },
  { value: 'YEAR', label: 'Năm' },
];

const GROUP_LABELS: Record<VatEstimateGroup, string> = {
  OUTPUT: 'Thuế đầu ra',
  OUTPUT_EXCLUDED: 'Đầu ra không hợp lệ',
  ELIGIBLE: 'Đủ điều kiện ngay',
  CONFIRMED: 'Đã có chứng từ',
  PENDING: 'Đang treo (cần chứng từ)',
  EXCLUDED: 'Bị loại',
  UNEVALUATED: 'Chưa đánh giá được',
};

const GROUP_ORDER: VatEstimateGroup[] = [
  'PENDING',
  'CONFIRMED',
  'ELIGIBLE',
  'EXCLUDED',
  'UNEVALUATED',
  'OUTPUT',
  'OUTPUT_EXCLUDED',
];

const REASON_LABELS: Record<VatEstimateReason, string> = {
  OUTPUT: 'Hóa đơn bán ra',
  INVALID: 'Hóa đơn không hợp lệ',
  BELOW_THRESHOLD: 'Dưới ngưỡng thanh toán không dùng tiền mặt',
  SINGLE_OVER_THRESHOLD: 'Từng tờ đạt ngưỡng',
  SAME_DAY_GROUP: 'Nhiều tờ cùng người bán, cùng ngày cộng lại đạt ngưỡng',
  CASH_CONFIRMED: 'Kế toán xác nhận trả tiền mặt',
  PENDING_XML: 'Chờ XML gốc',
  MANUAL_REVIEW: 'Chờ kiểm tra thủ công',
  AMOUNT_NOT_CONVERTED: 'Ngoại tệ thiếu tỷ giá',
  BEFORE_DECREE_181: 'Lập trước 01/07/2025',
};

const currentYear = dayjs().year();
const YEAR_OPTIONS = Array.from({ length: 8 }, (_, index) => currentYear - 6 + index).map((year) => ({
  value: year,
  label: `Năm ${year}`,
}));

function periodOptions(type: VatPeriodType) {
  return type === 'MONTH'
    ? Array.from({ length: 12 }, (_, index) => ({ value: index + 1, label: `Tháng ${index + 1}` }))
    : Array.from({ length: 4 }, (_, index) => ({ value: index + 1, label: `Quý ${index + 1}` }));
}

function money(value: number | null | undefined): string {
  return value === null || value === undefined ? '—' : formatCurrency(value);
}

function GroupTitle({ data, group }: { data: VatEstimateResponse; group: VatEstimateGroup }) {
  const total = data.groups.find((item) => item.group === group);
  return (
    <Space size={4}>
      <span>{GROUP_LABELS[group]}</span>
      <Tag>{total?.count ?? 0}</Tag>
    </Space>
  );
}

export function VatEstimatePage() {
  const { canWrite } = useAuth();
  const [periodType, setPeriodType] = useState<VatPeriodType>('MONTH');
  const [year, setYear] = useState(currentYear);
  const [period, setPeriod] = useState<number>(dayjs().month() + 1);
  const [carried, setCarried] = useState<number | null>(null);
  const [group, setGroup] = useState<VatEstimateGroup>('PENDING');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [selected, setSelected] = useState<string[]>([]);
  const [confirmOpen, setConfirmOpen] = useState(false);

  const query = useMemo<VatEstimateQuery>(
    () => ({
      year,
      periodType,
      period: periodType === 'YEAR' ? undefined : period,
      vatCarriedForwardVnd: carried ?? undefined,
      group,
      page,
      pageSize,
    }),
    [year, periodType, period, carried, group, page, pageSize],
  );

  const { data, isFetching, refetch } = useQuery({
    queryKey: ['vat-estimate', query],
    queryFn: () => reportsApi.getVatEstimate(query),
    placeholderData: keepPreviousData,
  });

  const resetPaging = () => {
    setPage(1);
    setSelected([]);
  };

  const columns: ColumnsType<VatEstimateInvoiceDto> = [
    {
      title: 'Hóa đơn',
      key: 'invoice',
      render: (_, row) => (
        <Space direction="vertical" size={0}>
          <Link to={`/invoices/${row.id}`}>
            {row.serialCode} / {row.invoiceNumber}
          </Link>
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {formatDate(row.issueDate)}
          </Typography.Text>
        </Space>
      ),
    },
    { title: 'Chiều', dataIndex: 'direction', render: (value: VatEstimateInvoiceDto['direction']) => <DirectionBadge direction={value} /> },
    {
      title: 'Đối tác',
      key: 'partner',
      render: (_, row) => (
        <Space direction="vertical" size={0}>
          <span>{row.partnerName || '—'}</span>
          <MaskedField value={row.partnerTaxCode} />
        </Space>
      ),
    },
    { title: 'Tổng thanh toán', dataIndex: 'totalAmountVnd', align: 'right', render: (value: number | null) => money(value) },
    { title: 'Thuế GTGT', dataIndex: 'totalVatVnd', align: 'right', render: (value: number | null) => money(value) },
    {
      title: 'Hình thức ghi trên HĐ',
      dataIndex: 'paymentMethod',
      render: (value: string | null) => value || 'Chưa có dữ liệu',
    },
    {
      title: 'Xác nhận của kế toán',
      dataIndex: 'paymentConfirmationStatus',
      render: (value: VatEstimateInvoiceDto['paymentConfirmationStatus'], row) =>
        row.direction === 'INPUT' ? (
          <Tag color={PAYMENT_CONFIRMATION_LABELS[value].color}>{PAYMENT_CONFIRMATION_LABELS[value].label}</Tag>
        ) : (
          '—'
        ),
    },
    { title: 'Lý do', dataIndex: 'reason', render: (value: VatEstimateReason) => REASON_LABELS[value] },
    { title: 'Hậu kiểm', dataIndex: 'auditStatus', render: (value: VatEstimateInvoiceDto['auditStatus']) => <AuditStatusBadge status={value} /> },
  ];

  const canConfirm = canWrite && group === 'PENDING';

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Card
        title={
          <Space>
            <CalculatorOutlined />
            <span>Bảng ước tính khấu trừ thuế GTGT</span>
          </Space>
        }
        extra={
          <Button icon={<ReloadOutlined />} onClick={() => void refetch()} loading={isFetching}>
            Tải lại
          </Button>
        }
      >
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          <Alert
            type="warning"
            showIcon
            message={data?.disclaimer ?? 'Bảng ước tính hỗ trợ rà soát, không thay thế tờ khai thuế GTGT chính thức.'}
            description={data?.dashboardNote}
          />
          <Space wrap>
            <Segmented<VatPeriodType>
              options={PERIOD_TYPE_OPTIONS}
              value={periodType}
              onChange={(value) => {
                setPeriodType(value);
                setPeriod(1);
                resetPaging();
              }}
            />
            <Select
              style={{ width: 120 }}
              value={year}
              options={YEAR_OPTIONS}
              onChange={(value) => {
                setYear(value);
                resetPaging();
              }}
            />
            {periodType !== 'YEAR' && (
              <Select
                style={{ width: 120 }}
                value={period}
                options={periodOptions(periodType)}
                onChange={(value) => {
                  setPeriod(value);
                  resetPaging();
                }}
              />
            )}
            <InputNumber<number>
              style={{ width: 280 }}
              min={0}
              value={carried}
              addonBefore="VAT kỳ trước chuyển sang"
              placeholder="0"
              formatter={(value) => (value === undefined || value === null ? '' : `${value}`.replace(/\B(?=(\d{3})+(?!\d))/g, '.'))}
              parser={(value) => Number((value ?? '').replace(/\./g, '')) || 0}
              onChange={(value) => {
                setCarried(value);
                resetPaging();
              }}
            />
          </Space>
          {data && !data.vatMethodConfigured && (
            <Alert
              type="info"
              showIcon
              message="Công ty chưa chọn phương pháp tính thuế GTGT nên đang tạm tính theo phương pháp khấu trừ."
              description="Quản trị viên chọn phương pháp ở trang Thông tin doanh nghiệp."
            />
          )}
          {data && !data.applicable && <Alert type="info" showIcon message={data.notApplicableReason} />}
        </Space>
      </Card>

      {data && (
        <>
          <Row gutter={[16, 16]}>
            <Col xs={24} sm={12} xl={6}>
              <Card>
                <Statistic title="Thuế GTGT đầu ra" value={money(data.outputVatVnd)} />
              </Card>
            </Col>
            <Col xs={24} sm={12} xl={6}>
              <Card>
                <Statistic
                  title="Đầu vào được khấu trừ"
                  value={money(data.deductibleVatVnd)}
                  valueStyle={{ color: '#389e0d' }}
                />
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  Đủ điều kiện ngay {money(data.eligibleVatVnd)} + đã có chứng từ {money(data.confirmedVatVnd)}
                </Typography.Text>
              </Card>
            </Col>
            <Col xs={24} sm={12} xl={6}>
              <Card>
                <Statistic title="Đang treo chờ chứng từ" value={money(data.pendingVatVnd)} valueStyle={{ color: '#d46b08' }} />
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  Bị loại {money(data.excludedVatVnd)}
                </Typography.Text>
              </Card>
            </Col>
            <Col xs={24} sm={12} xl={6}>
              <Card>
                {data.applicable && data.payableVnd !== null && data.payableVnd > 0 ? (
                  <Statistic title="Ước tính phải nộp" value={money(data.payableVnd)} valueStyle={{ color: '#cf1322' }} />
                ) : (
                  <Statistic
                    title="Ước tính còn được khấu trừ chuyển kỳ sau"
                    value={money(data.creditCarriedForwardVnd)}
                    valueStyle={{ color: '#1677ff' }}
                  />
                )}
                {data.applicable && (
                  <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                    Nếu bổ sung đủ chứng từ:{' '}
                    {data.scenarioPayableVnd !== null && data.scenarioPayableVnd > 0
                      ? `phải nộp ${money(data.scenarioPayableVnd)}`
                      : `còn được khấu trừ ${money(data.scenarioCreditCarriedForwardVnd)}`}
                  </Typography.Text>
                )}
              </Card>
            </Col>
          </Row>

          <Card size="small">
            <Descriptions size="small" column={{ xs: 1, md: 2, xl: 3 }}>
              <Descriptions.Item label="Kỳ">
                {formatDate(data.fromDate)} – {formatDate(data.toDate)}
              </Descriptions.Item>
              <Descriptions.Item label="Ngưỡng cần chứng từ">{money(data.cashlessThresholdVnd)} (đã gồm thuế)</Descriptions.Item>
              <Descriptions.Item label="Công thức">
                Đầu ra − (đủ điều kiện ngay + đã có chứng từ) − VAT kỳ trước ({money(data.carriedForwardVnd)}) ={' '}
                {money(data.differenceVnd)}
              </Descriptions.Item>
              <Descriptions.Item label="Hóa đơn WARNING đã tính">{data.warningInvoiceCount} tờ, nên rà soát</Descriptions.Item>
              <Descriptions.Item label="Căn cứ" span={2}>
                <Space wrap size={4} split={<Typography.Text type="secondary">;</Typography.Text>}>
                  {data.legalBases.map((basis) => (
                    <a key={`${basis.document}-${basis.provision}`} href={basis.sourceUrl} target="_blank" rel="noopener noreferrer">
                      {basis.provision} {basis.document}
                    </a>
                  ))}
                </Space>
              </Descriptions.Item>
            </Descriptions>
          </Card>

          <Card>
            <Tabs
              activeKey={group}
              onChange={(key) => {
                setGroup(key as VatEstimateGroup);
                resetPaging();
              }}
              items={GROUP_ORDER.map((key) => ({ key, label: <GroupTitle data={data} group={key} /> }))}
            />
            {canConfirm && (
              <Space style={{ marginBottom: 12 }}>
                <Button
                  type="primary"
                  icon={<CheckCircleOutlined />}
                  disabled={selected.length === 0}
                  onClick={() => setConfirmOpen(true)}
                >
                  Xác nhận chứng từ ({selected.length})
                </Button>
                <Typography.Text type="secondary">Chọn một hoặc nhiều hóa đơn, ví dụ các tờ tách trong cùng ngày.</Typography.Text>
              </Space>
            )}
            <Table<VatEstimateInvoiceDto>
              rowKey="id"
              size="small"
              loading={isFetching}
              columns={columns}
              dataSource={data.items}
              rowSelection={
                canConfirm
                  ? { selectedRowKeys: selected, onChange: (keys) => setSelected(keys.map(String)) }
                  : undefined
              }
              scroll={{ x: 1100 }}
              pagination={{
                current: data.page,
                pageSize: data.pageSize,
                total: data.totalCount,
                showSizeChanger: true,
                pageSizeOptions: PAGE_SIZE_OPTIONS,
                showTotal: (total) => `${total} hóa đơn`,
                onChange: (nextPage, nextSize) => {
                  setPage(nextSize !== pageSize ? 1 : nextPage);
                  setPageSize(nextSize);
                  setSelected([]);
                },
              }}
            />
          </Card>

          <Card size="small" title="Giới hạn của bảng ước tính">
            <ul style={{ margin: 0, paddingLeft: 20 }}>
              {data.limitations.map((item) => (
                <li key={item}>
                  <Typography.Text type="secondary">{item}</Typography.Text>
                </li>
              ))}
            </ul>
          </Card>
        </>
      )}

      <PaymentConfirmationModal
        open={confirmOpen}
        invoiceIds={selected}
        onClose={() => setConfirmOpen(false)}
        onSaved={() => setSelected([])}
      />
    </Space>
  );
}
