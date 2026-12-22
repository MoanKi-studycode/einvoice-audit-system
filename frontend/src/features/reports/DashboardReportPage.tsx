import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  FileExcelOutlined,
  QuestionCircleOutlined,
  ReloadOutlined,
  SafetyCertificateOutlined,
  WarningOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  DatePicker,
  Empty,
  Row,
  Select,
  Space,
  Spin,
  Statistic,
  Switch,
  Table,
  Tooltip as AntdTooltip,
  Typography,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import dayjs, { type Dayjs } from 'dayjs';
import {
  Bar,
  CartesianGrid,
  ComposedChart,
  Legend,
  Line,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { reportsApi } from '../../api/endpoints/reports';
import { MaskedField } from '../../components/MaskedField';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import { AuditStatusBadge } from '../../components/StatusBadge';
import { useAuth } from '../../context/AuthContext';
import type {
  ExpiringCertAlertDto,
  InvoiceDirection,
  ReportExportFormat,
  StatusBreakdownDto,
  TopPartnerDto,
} from '../../types';
import { formatCurrency, formatDate, formatDateTimeVn, triggerBlobDownload } from '../../utils/format';
import { matchesSearch } from '../../utils/tableSearch';
import { PriceAnomalyTable } from './PriceAnomalyTable';

const { RangePicker } = DatePicker;

const EXPORT_FORMATS: { value: ReportExportFormat; label: string; description: string; needsUnmaskedData: boolean }[] = [
  {
    value: 'STANDARD',
    label: 'Bảng kê hóa đơn (tiêu chuẩn)',
    description: 'Mỗi hóa đơn một dòng, có tổng cộng VND như trước đây.',
    needsUnmaskedData: false,
  },
  {
    value: 'VAT_RATE_SUMMARY',
    label: 'Bảng kê đối chiếu nội bộ theo thuế suất (hỗ trợ lập tờ khai 01/GTGT trên HTKK)',
    description:
      'Hai sheet bán ra và mua vào, chia nhóm KCT, 0%, 5%, 8%, 10%, KKKNT, có dòng cộng từng nhóm. Dùng để đối chiếu khi lập tờ khai, không phải phụ lục nộp kèm. Không gồm hóa đơn không hợp lệ.',
    needsUnmaskedData: true,
  },
  {
    value: 'LINE_ITEMS',
    label: 'Bảng kê chi tiết theo dòng hàng (Flat Accounting Excel)',
    description:
      'Một sheet phẳng, mỗi dòng hàng một dòng, không gộp ô, không dòng tổng, để tự ánh xạ cột khi nhập vào phần mềm kế toán. Không gồm hóa đơn không hợp lệ.',
    needsUnmaskedData: true,
  },
];

export function DashboardReportPage() {
  const [direction, setDirection] = useState<InvoiceDirection | undefined>(undefined);
  const [dateRange, setDateRange] = useState<[Dayjs | null, Dayjs | null]>([
    dayjs().subtract(11, 'month').startOf('month'),
    dayjs(),
  ]);
  const [onlyVerified, setOnlyVerified] = useState(false);
  const [exportFormat, setExportFormat] = useState<ReportExportFormat>('STANDARD');
  const { user } = useAuth();
  const exportFormats = EXPORT_FORMATS.filter((item) => !item.needsUnmaskedData || user?.role !== 'OWNER');
  const selectedFormat = exportFormats.find((item) => item.value === exportFormat) ?? EXPORT_FORMATS[0];
  const [partnerSearch, setPartnerSearch] = useState('');

  const fromDate = dateRange[0]?.format('YYYY-MM-DD');
  const toDate = dateRange[1]?.format('YYYY-MM-DD');

  const { data, isLoading, isFetching, refetch } = useQuery({
    queryKey: ['reports-summary', { direction, fromDate, toDate }],
    queryFn: () => reportsApi.getSummary({ direction, fromDate, toDate }),
  });

  const exportExcelMutation = useMutation({
    mutationFn: () => reportsApi.exportExcel({ direction, fromDate, toDate, onlyVerified, format: selectedFormat.value }),
    onSuccess: ({ blob, filename }) => {
      triggerBlobDownload(blob, filename);
      message.success(`Đã xuất bảng kê Excel (${filename}).`);
    },
  });

  const statusColumns: ColumnsType<StatusBreakdownDto> = [
    {
      title: 'Trạng thái',
      dataIndex: 'status',
      key: 'status',
      render: (s) => <AuditStatusBadge status={s} />,
    },
    { title: 'Số lượng', dataIndex: 'count', key: 'count', align: 'right' },
    {
      title: 'Tổng tiền thanh toán',
      dataIndex: 'totalAmount',
      key: 'totalAmount',
      align: 'right',
      render: (v: number) => <Typography.Text strong>{formatCurrency(v)}</Typography.Text>,
    },
  ];

  const partnerColumns: ColumnsType<TopPartnerDto> = [
    {
      title: 'MST đối tác',
      dataIndex: 'partnerTaxCode',
      key: 'partnerTaxCode',
      width: 150,
      render: (v: string) => <MaskedField value={v} />,
    },
    { title: 'Tên đối tác', dataIndex: 'partnerName', key: 'partnerName' },
    { title: 'Số HĐ', dataIndex: 'invoiceCount', key: 'invoiceCount', align: 'right', width: 80 },
    {
      title: 'Tổng giá trị',
      dataIndex: 'totalAmount',
      key: 'totalAmount',
      align: 'right',
      width: 160,
      render: (v: number) => <Typography.Text strong>{formatCurrency(v)}</Typography.Text>,
    },
  ];

  const renderCertAlert = (cert: ExpiringCertAlertDto) => {
    const isCritical = cert.severity === 'EXPIRED' || cert.severity === 'CRITICAL';
    const statusLabel =
      cert.daysRemaining <= 0
        ? `Đã hết hạn ${Math.abs(cert.daysRemaining)} ngày`
        : `Còn ${cert.daysRemaining} ngày (ngưỡng ${cert.alertThresholdDays} ngày)`;

    return (
      <Alert
        key={cert.certificateThumbprint || cert.certificateSerialNumber}
        type={isCritical ? 'error' : 'warning'}
        showIcon
        icon={<SafetyCertificateOutlined />}
        message={`Cảnh báo chứng thư số đầu ra sắp hết hạn: ${cert.commonName || cert.subject}`}
        description={`Số sê-ri: ${cert.certificateSerialNumber || '—'} | Hết hạn lúc: ${formatDateTimeVn(cert.notAfterUtc)} | ${statusLabel}. Vui lòng gia hạn chữ ký số kịp thời để tránh gián đoạn xuất hóa đơn.`}
      />
    );
  };

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card>
        <Row gutter={[12, 12]} align="middle" justify="space-between">
          <Col xs={24} lg={14}>
            <Space wrap>
              <Select<InvoiceDirection>
                allowClear
                style={{ width: 190 }}
                placeholder="Tất cả chiều hóa đơn"
                value={direction}
                onChange={setDirection}
                options={[
                  { value: 'INPUT', label: 'Hóa đơn Đầu vào' },
                  { value: 'OUTPUT', label: 'Hóa đơn Đầu ra' },
                ]}
              />
              <RangePicker
                format="DD/MM/YYYY"
                value={dateRange}
                onChange={(range) => setDateRange(range ?? [null, null])}
              />
              <Button icon={<ReloadOutlined />} loading={isFetching} onClick={() => void refetch()}>
                Cập nhật
              </Button>
            </Space>
          </Col>
          <Col xs={24} lg={10} style={{ textAlign: 'right' }}>
            <Space wrap>
              <AntdTooltip title="Khi bật, bảng kê Excel chỉ xuất hóa đơn đạt trạng thái Đã xác thực và bỏ qua các hóa đơn đang có Cảnh báo.">
                <Space size={6}>
                  <Switch checked={onlyVerified} onChange={setOnlyVerified} />
                  <Typography.Text>Chỉ xuất hóa đơn Đã xác thực</Typography.Text>
                  <QuestionCircleOutlined style={{ color: '#8c8c8c' }} />
                </Space>
              </AntdTooltip>
              <AntdTooltip title={selectedFormat.description}>
                <Select<ReportExportFormat>
                  style={{ width: 320 }}
                  value={selectedFormat.value}
                  onChange={setExportFormat}
                  options={exportFormats.map((item) => ({ value: item.value, label: item.label }))}
                  popupMatchSelectWidth={false}
                  aria-label="Định dạng bảng kê Excel"
                />
              </AntdTooltip>
              <Button
                type="primary"
                icon={<FileExcelOutlined />}
                loading={exportExcelMutation.isPending}
                onClick={() => exportExcelMutation.mutate()}
              >
                Xuất bảng kê Excel (.xlsx)
              </Button>
            </Space>
            <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0, fontSize: 12 }}>
              {selectedFormat.description}
            </Typography.Paragraph>
          </Col>
        </Row>
      </Card>

      {isLoading || !data ? (
        <div style={{ padding: 64, textAlign: 'center' }}>
          <Spin size="large" tip="Đang tổng hợp số liệu báo cáo..." />
        </div>
      ) : (
        <>
          {data.unconvertedInvoiceCount > 0 && (
            <Alert
              type="warning"
              showIcon
              message={`${data.unconvertedInvoiceCount} hóa đơn ngoại tệ thiếu tỷ giá chưa được cộng vào tổng tiền`}
              description="Các hóa đơn ghi ngoại tệ (DVTTe khác VND) nhưng không có tỷ giá hợp lệ (TGia trống hoặc ≤ 0) không thể quy đổi sang VND nên đang bị loại khỏi các số tổng bên dưới. Vui lòng kiểm tra lại tệp XML gốc với người bán."
            />
          )}

          {data.expiringCertAlerts.length > 0 && (
            <Space direction="vertical" size="small" style={{ width: '100%' }}>
              {data.expiringCertAlerts.map(renderCertAlert)}
            </Space>
          )}

          <Row gutter={[16, 16]}>
            <Col xs={24} sm={12} lg={6}>
              <Card>
                <Statistic title="Tổng hóa đơn hiệu lực" value={data.totalInvoices} suffix="HĐ" />
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  Đã loại trừ hóa đơn không hợp lệ, đã xóa, thay thế, hủy
                </Typography.Text>
              </Card>
            </Col>
            <Col xs={24} sm={12} lg={6}>
              <Card>
                <Statistic title="Tổng tiền chưa thuế (quy đổi VND)" value={formatCurrency(data.totalBeforeTax)} />
              </Card>
            </Col>
            <Col xs={24} sm={12} lg={6}>
              <Card>
                <Statistic title="Tổng tiền thuế GTGT (quy đổi VND)" value={formatCurrency(data.totalVat)} />
              </Card>
            </Col>
            <Col xs={24} sm={12} lg={6}>
              <Card>
                <Statistic
                  title="Tổng tiền thanh toán (quy đổi VND)"
                  value={formatCurrency(data.totalAmount)}
                  valueStyle={{ color: '#1677ff' }}
                />
              </Card>
            </Col>
          </Row>

          <Card title={`Xu hướng giá trị hóa đơn theo tháng (${formatDate(data.fromDate)} — ${formatDate(data.toDate)})`}>
            {data.monthlyTrend.length === 0 ? (
              <Empty description="Chưa có dữ liệu hóa đơn trong kỳ đã chọn" />
            ) : (
              <div style={{ width: '100%', height: 340 }}>
                <ResponsiveContainer width="100%" height="100%">
                  <ComposedChart data={data.monthlyTrend} margin={{ top: 10, right: 24, left: 20, bottom: 5 }}>
                    <CartesianGrid strokeDasharray="3 3" />
                    <XAxis dataKey="month" />
                    <YAxis
                      yAxisId="left"
                      tickFormatter={(v: number) => `${(v / 1_000_000).toFixed(1)}tr`}
                    />
                    <YAxis yAxisId="right" orientation="right" allowDecimals={false} />
                    <Tooltip
                      formatter={(value: number, name: string) =>
                        name === 'Số hóa đơn' ? [`${value} HĐ`, name] : [formatCurrency(value), name]
                      }
                    />
                    <Legend />
                    <Bar yAxisId="left" dataKey="totalBeforeTax" name="Tiền chưa thuế" fill="#69b1ff" radius={[4, 4, 0, 0]} />
                    <Bar yAxisId="left" dataKey="totalVat" name="Tiền thuế GTGT" fill="#95de64" radius={[4, 4, 0, 0]} />
                    <Line
                      yAxisId="left"
                      type="monotone"
                      dataKey="totalAmount"
                      name="Tổng thanh toán"
                      stroke="#1677ff"
                      strokeWidth={2}
                    />
                    <Line
                      yAxisId="right"
                      type="monotone"
                      dataKey="invoiceCount"
                      name="Số hóa đơn"
                      stroke="#fa8c16"
                      strokeDasharray="4 4"
                    />
                  </ComposedChart>
                </ResponsiveContainer>
              </div>
            )}
          </Card>

          <Row gutter={[16, 16]}>
            <Col xs={24} lg={10}>
              <Card title="Phân bổ theo trạng thái kiểm tra" style={{ height: '100%' }}>
                <Table<StatusBreakdownDto>
                  rowKey="status"
                  columns={statusColumns}
                  dataSource={data.totalsByStatus}
                  footer={() => 'Hóa đơn Không hợp lệ chỉ được liệt kê ở đây, không cộng vào các số tổng của báo cáo.'}
                  locale={{ emptyText: 'Chưa có hóa đơn nào trong kỳ đã chọn.' }}
                  pagination={false}
                  size="small"
                />
              </Card>
            </Col>
            <Col xs={24} lg={14}>
              <Card title="Top 10 đối tác có giá trị lớn nhất" style={{ height: '100%' }}>
                <TableToolbar
                  searchValue={partnerSearch}
                  onSearchChange={setPartnerSearch}
                  searchPlaceholder="Tìm theo tên hoặc MST đối tác"
                  onReset={() => setPartnerSearch('')}
                />
                <Table<TopPartnerDto>
                  rowKey={(r) => r.partnerTaxCode}
                  columns={partnerColumns}
                  dataSource={data.topPartners.filter((r) => matchesSearch(partnerSearch, r.partnerName, r.partnerTaxCode))}
                  locale={{
                    emptyText: filteredEmptyText(partnerSearch.trim().length > 0, 'Chưa có đối tác nào trong kỳ đã chọn.'),
                  }}
                  pagination={false}
                  size="small"
                />
              </Card>
            </Col>
          </Row>

          <Card
            title={
              <Space>
                <WarningOutlined style={{ color: '#cf1322' }} />
                <span>Cảnh báo biến động đơn giá bất thường ({data.priceAnomalies.length})</span>
              </Space>
            }
          >
            <PriceAnomalyTable rows={data.priceAnomalies} />
          </Card>
        </>
      )}
    </Space>
  );
}
