import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CloudUploadOutlined,
  DeleteOutlined,
  DownloadOutlined,
  EyeOutlined,
  FilePdfOutlined,
  FileTextOutlined,
  InfoCircleOutlined,
  ReloadOutlined,
  RollbackOutlined,
  SearchOutlined,
} from '@ant-design/icons';
import {
  Button,
  Card,
  Col,
  DatePicker,
  Form,
  Input,
  Modal,
  Row,
  Select,
  Space,
  Statistic,
  Switch,
  Table,
  Tag,
  Tooltip,
  Typography,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import type { Dayjs } from 'dayjs';
import { invoicesApi } from '../../api/endpoints/invoices';
import { ActionImpact, DangerModalTitle } from '../../components/ActionImpact';
import { MaskedField } from '../../components/MaskedField';
import { AuditStatusBadge, DirectionBadge, LifecycleStatusBadge } from '../../components/StatusBadge';
import { useAuth } from '../../context/AuthContext';
import { useConfirmDialogs } from '../../hooks/useConfirmDialogs';
import type { AuditStatus, InvoiceDirection, InvoiceListItemDto, InvoiceListQuery } from '../../types';
import {
  formatCurrency,
  formatDate,
  formatDateTimeVn,
  formatExchangeRate,
  isDomesticCurrency,
  triggerBlobDownload,
} from '../../utils/format';

const { RangePicker } = DatePicker;

interface SoftDeleteFormValues {
  reason: string;
}

export function InvoiceListPage() {
  const { canWrite, canAccessRawFiles, isAdmin } = useAuth();
  const queryClient = useQueryClient();
  const { confirmSafe } = useConfirmDialogs();

  const [direction, setDirection] = useState<InvoiceDirection | undefined>(undefined);
  const [status, setStatus] = useState<AuditStatus | undefined>(undefined);
  const [dateRange, setDateRange] = useState<[Dayjs | null, Dayjs | null] | null>(null);
  const [searchInput, setSearchInput] = useState('');
  const [appliedSearch, setAppliedSearch] = useState('');
  const [includeDeleted, setIncludeDeleted] = useState(false);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [selectedRowKeys, setSelectedRowKeys] = useState<React.Key[]>([]);

  const [deleteTarget, setDeleteTarget] = useState<InvoiceListItemDto | null>(null);
  const [restoringId, setRestoringId] = useState<string | null>(null);
  const [deleteForm] = Form.useForm<SoftDeleteFormValues>();

  const queryParams: InvoiceListQuery = {
    direction,
    status,
    fromDate: dateRange?.[0] ? dateRange[0].format('YYYY-MM-DD') : undefined,
    toDate: dateRange?.[1] ? dateRange[1].format('YYYY-MM-DD') : undefined,
    search: appliedSearch || undefined,
    includeDeleted: isAdmin && includeDeleted ? true : undefined,
    page,
    pageSize,
  };

  const { data, isLoading, isFetching, refetch } = useQuery({
    queryKey: ['invoices', queryParams],
    queryFn: () => invoicesApi.list(queryParams),
  });

  const exportZipMutation = useMutation({
    mutationFn: (invoiceIds: string[]) => invoicesApi.exportZip({ invoiceIds }),
    onSuccess: ({ blob, filename }) => {
      triggerBlobDownload(blob, filename);
      message.success(`Đã xuất gói lưu trữ ZIP (${filename}).`);
    },
  });

  const softDeleteMutation = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) =>
      invoicesApi.softDelete(id, { reason }),
    onSuccess: () => {
      message.success('Đã xóa hóa đơn và ghi nhận vào lịch sử thao tác.');
      setDeleteTarget(null);
      deleteForm.resetFields();
      setSelectedRowKeys([]);
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
    },
  });

  const restoreMutation = useMutation({
    mutationFn: (id: string) => invoicesApi.restore(id),
    onMutate: (id) => {
      setRestoringId(id);
    },
    onSuccess: () => {
      message.success('Đã khôi phục hóa đơn thành công và ghi nhận vào nhật ký kiểm toán.');
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
    },
    onSettled: () => {
      setRestoringId(null);
    },
  });

  const handleConfirmSoftDelete = async () => {
    if (!deleteTarget) {
      return;
    }
    const values = await deleteForm.validateFields();
    softDeleteMutation.mutate({ id: deleteTarget.id, reason: values.reason.trim() });
  };

  const columns: ColumnsType<InvoiceListItemDto> = [
    {
      title: 'Chiều',
      dataIndex: 'direction',
      key: 'direction',
      width: 96,
      render: (dir: InvoiceDirection) => <DirectionBadge direction={dir} />,
    },
    {
      title: 'Ký hiệu / Số HĐ',
      key: 'number',
      width: 170,
      render: (_, record) => (
        <Space direction="vertical" size={0}>
          {record.isDeleted ? (
            <Typography.Text delete type="secondary" strong>
              {record.templateCode}
              {record.serialCode} — {record.invoiceNumber}
            </Typography.Text>
          ) : (
            <Link to={`/invoices/${record.id}`}>
              <Typography.Text strong style={{ color: '#1677ff' }}>
                {record.templateCode}
                {record.serialCode} — {record.invoiceNumber}
              </Typography.Text>
            </Link>
          )}
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            Ngày lập: {formatDate(record.issueDate)}
          </Typography.Text>
        </Space>
      ),
    },
    {
      title: 'Người bán',
      key: 'seller',
      render: (_, record) => (
        <Space direction="vertical" size={0}>
          <Typography.Text strong>{record.sellerName}</Typography.Text>
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            MST: <MaskedField value={record.sellerTaxCode} />
          </Typography.Text>
        </Space>
      ),
    },
    {
      title: 'Người mua',
      key: 'buyer',
      render: (_, record) => (
        <Space direction="vertical" size={0}>
          <Typography.Text>{record.buyerName || '—'}</Typography.Text>
          {record.buyerTaxCode && (
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              MST: <MaskedField value={record.buyerTaxCode} />
            </Typography.Text>
          )}
        </Space>
      ),
    },
    {
      title: 'Tổng thanh toán',
      dataIndex: 'totalAmount',
      key: 'totalAmount',
      align: 'right',
      width: 190,
      render: (amount: number, record) =>
        isDomesticCurrency(record.currencyCode) ? (
          <Typography.Text strong>{formatCurrency(amount, record.currencyCode)}</Typography.Text>
        ) : (
          <Space direction="vertical" size={0} style={{ alignItems: 'flex-end' }}>
            <Typography.Text strong>{formatCurrency(amount, record.currencyCode)}</Typography.Text>
            {record.totalAmountVnd !== null ? (
              <Tooltip title={`Tỷ giá ${formatExchangeRate(record.exchangeRate)} / ${record.currencyCode}`}>
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  ≈ {formatCurrency(record.totalAmountVnd)}
                </Typography.Text>
              </Tooltip>
            ) : (
              <Tag color="orange" style={{ marginInlineEnd: 0 }}>
                Thiếu tỷ giá
              </Tag>
            )}
          </Space>
        ),
    },
    {
      title: 'Tệp gốc',
      key: 'files',
      width: 88,
      align: 'center',
      render: (_, record) => (
        <Space size={10}>
          <Tooltip title={record.hasXml ? 'Tệp XML gốc (đã lưu trữ)' : 'Thiếu tệp XML gốc'}>
            <FileTextOutlined
              style={{
                fontSize: 18,
                color: record.hasXml ? '#1677ff' : '#d9d9d9',
                cursor: 'default',
              }}
            />
          </Tooltip>
          <Tooltip title={record.hasPdf ? 'Tệp PDF gốc (đã lưu trữ)' : 'Chưa có tệp PDF gốc'}>
            <FilePdfOutlined
              style={{
                fontSize: 18,
                color: record.hasPdf ? '#fa541c' : '#d9d9d9',
                cursor: 'default',
              }}
            />
          </Tooltip>
        </Space>
      ),
    },
    {
      title: 'Trạng thái',
      key: 'status',
      width: 175,
      render: (_, record) => (
        <Space direction="vertical" size={4}>
          {record.isDeleted ? (
            <>
              <Tag color="red">Đã xóa mềm</Tag>
              {record.deletedReason && (
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  Lý do: {record.deletedReason}
                </Typography.Text>
              )}
              {record.deletedAt && (
                <Typography.Text type="secondary" style={{ fontSize: 11 }}>
                  Xóa lúc: {formatDateTimeVn(record.deletedAt)}
                </Typography.Text>
              )}
            </>
          ) : (
            <>
              <AuditStatusBadge status={record.auditStatus} />
              {record.lifecycleStatus !== 'ORIGINAL' && (
                <LifecycleStatusBadge status={record.lifecycleStatus} />
              )}
            </>
          )}
        </Space>
      ),
    },
    {
      title: 'Thao tác',
      key: 'actions',
      width: 130,
      fixed: 'right',
      render: (_, record) =>
        record.isDeleted ? (
          isAdmin ? (
            <Button
              type="link"
              size="small"
              icon={<RollbackOutlined />}
              loading={restoringId === record.id}
              onClick={() =>
                confirmSafe({
                  title: 'Khôi phục hóa đơn',
                  target: `${record.templateCode}${record.serialCode} — ${record.invoiceNumber} (${record.sellerName})`,
                  consequences: [
                    'Hóa đơn trở lại danh sách theo dõi, báo cáo tổng hợp và bảng kê Excel.',
                    'Hệ thống từ chối khôi phục nếu đã có hóa đơn khác cùng khóa (MST, mẫu số, ký hiệu, số).',
                    'Thao tác được ghi vào nhật ký kiểm toán.',
                  ],
                  okText: 'Khôi phục',
                  onConfirm: () => restoreMutation.mutateAsync(record.id),
                })
              }
            >
              Khôi phục
            </Button>
          ) : null
        ) : (
          <Space size="small">
            <Link to={`/invoices/${record.id}`}>
              <Tooltip title="Xem chi tiết">
                <Button type="link" size="small" icon={<EyeOutlined />} aria-label="Xem chi tiết hóa đơn" />
              </Tooltip>
            </Link>
            {canWrite && (
              <Tooltip title="Xóa hóa đơn">
                <Button
                  type="link"
                  danger
                  size="small"
                  icon={<DeleteOutlined />}
                  aria-label="Xóa hóa đơn"
                  onClick={() => {
                    setDeleteTarget(record);
                    deleteForm.resetFields();
                  }}
                />
              </Tooltip>
            )}
          </Space>
        ),
    },
  ];

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Card>
        <Row gutter={[12, 12]} align="middle">
          <Col xs={24} sm={12} md={5}>
            <Select<InvoiceDirection>
              allowClear
              style={{ width: '100%' }}
              placeholder="Tất cả chiều hóa đơn"
              value={direction}
              onChange={(val) => {
                setDirection(val);
                setPage(1);
              }}
              options={[
                { value: 'INPUT', label: 'Hóa đơn Đầu vào' },
                { value: 'OUTPUT', label: 'Hóa đơn Đầu ra' },
              ]}
            />
          </Col>

          <Col xs={24} sm={12} md={5}>
            <Select<AuditStatus>
              allowClear
              style={{ width: '100%' }}
              placeholder="Trạng thái kiểm tra"
              value={status}
              onChange={(val) => {
                setStatus(val);
                setPage(1);
              }}
              options={[
                { value: 'VERIFIED', label: 'Đã xác thực' },
                { value: 'WARNING', label: 'Cảnh báo' },
                { value: 'INVALID', label: 'Không hợp lệ' },
                { value: 'PENDING_XML', label: 'Chờ XML gốc' },
                { value: 'MANUAL_REVIEW', label: 'Cần nhập thủ công' },
              ]}
            />
          </Col>

          <Col xs={24} sm={12} md={6}>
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

          <Col xs={24} sm={12} md={8}>
            <Input.Search
              allowClear
              placeholder="Tìm MST, tên đối tác, số HĐ, ký hiệu, mã CQT..."
              value={searchInput}
              onChange={(e) => {
                setSearchInput(e.target.value);
                if (!e.target.value) {
                  setAppliedSearch('');
                  setPage(1);
                }
              }}
              onSearch={(value) => {
                setAppliedSearch(value.trim());
                setPage(1);
              }}
              enterButton={<SearchOutlined />}
            />
          </Col>

          {isAdmin && (
            <Col xs={24}>
              <Space align="center">
                <Switch
                  checked={includeDeleted}
                  onChange={(checked) => {
                    setIncludeDeleted(checked);
                    setSelectedRowKeys([]);
                    setPage(1);
                  }}
                />
                <Typography.Text>Xem hóa đơn đã xóa mềm (chỉ Quản trị viên)</Typography.Text>
              </Space>
            </Col>
          )}
        </Row>
      </Card>

      <Card
        title={
          <Space size="large" wrap>
            <Statistic title="Tổng hóa đơn (theo bộ lọc)" value={data?.totalCount ?? 0} />
            <Statistic
              title={
                <Space size={4}>
                  <span>Tổng tiền hiệu lực quy đổi VND (trừ HĐ không hợp lệ/thay thế/hủy)</span>
                  <Tooltip title="Chỉ cộng các hóa đơn còn hiệu lực (loại trừ hóa đơn Không hợp lệ, Đã thay thế và Đã hủy). Hóa đơn ngoại tệ được quy đổi sang VND theo tỷ giá ghi trên hóa đơn, đồng nhất với số liệu trên màn hình Báo cáo và Bảng kê Excel.">
                    <InfoCircleOutlined style={{ color: '#8c8c8c', cursor: 'help' }} />
                  </Tooltip>
                </Space>
              }
              value={formatCurrency(data?.totalAmountSum ?? 0)}
              valueStyle={{ color: '#1677ff' }}
            />
            {(data?.unconvertedInvoiceCount ?? 0) > 0 && (
              <Tooltip title="Hóa đơn ghi ngoại tệ nhưng thiếu tỷ giá (TGia trống hoặc ≤ 0) không quy đổi được sang VND nên chưa được cộng vào tổng tiền.">
                <Tag color="orange" icon={<InfoCircleOutlined />}>
                  {data?.unconvertedInvoiceCount} HĐ ngoại tệ thiếu tỷ giá chưa được cộng
                </Tag>
              </Tooltip>
            )}
          </Space>
        }
        extra={
          <Space wrap>
            {canAccessRawFiles && (
              <Button
                icon={<DownloadOutlined />}
                disabled={selectedRowKeys.length === 0}
                loading={exportZipMutation.isPending}
                onClick={() => exportZipMutation.mutate(selectedRowKeys.map(String))}
              >
                Tải ZIP đã chọn ({selectedRowKeys.length})
              </Button>
            )}
            {canWrite && (
              <Link to="/upload">
                <Button type="primary" icon={<CloudUploadOutlined />}>
                  Tải lên hóa đơn
                </Button>
              </Link>
            )}
            <Button icon={<ReloadOutlined />} loading={isFetching} onClick={() => void refetch()}>
              Làm mới
            </Button>
          </Space>
        }
      >
        <Table<InvoiceListItemDto>
          rowKey="id"
          loading={isLoading}
          columns={columns}
          dataSource={data?.items ?? []}
          locale={{
            emptyText:
              direction || status || dateRange || appliedSearch
                ? 'Không có hóa đơn nào khớp với từ khóa hoặc bộ lọc đã chọn.'
                : 'Chưa có hóa đơn nào trong hệ thống.',
          }}
          scroll={{ x: 1100 }}
          rowSelection={
            canAccessRawFiles
              ? {
                  selectedRowKeys,
                  onChange: setSelectedRowKeys,
                  getCheckboxProps: (record) => ({
                    disabled: Boolean(record.isDeleted),
                  }),
                }
              : undefined
          }
          pagination={{
            current: page,
            pageSize,
            total: data?.totalCount ?? 0,
            showSizeChanger: true,
            pageSizeOptions: [10, 20, 50, 100],
            showTotal: (total, range) => `${range[0]}–${range[1]} / ${total} hóa đơn`,
            onChange: (nextPage, nextSize) => {
              setPage(nextPage);
              setPageSize(nextSize);
            },
          }}
        />
      </Card>

      <Modal
        title={<DangerModalTitle>Xóa hóa đơn</DangerModalTitle>}
        open={deleteTarget !== null}
        okText="Xóa hóa đơn"
        okButtonProps={{ danger: true, loading: softDeleteMutation.isPending }}
        cancelText="Hủy"
        onOk={() => void handleConfirmSoftDelete()}
        onCancel={() => {
          setDeleteTarget(null);
          deleteForm.resetFields();
        }}
      >
        {deleteTarget && (
          <Space direction="vertical" size="middle" style={{ width: '100%' }}>
            <ActionImpact
              tone="danger"
              target={`${deleteTarget.templateCode}${deleteTarget.serialCode} — ${deleteTarget.invoiceNumber} (${deleteTarget.sellerName})`}
              consequences={[
                'Hóa đơn bị gỡ khỏi danh sách theo dõi, báo cáo tổng hợp và bảng kê Excel.',
                'Tệp gốc XML/PDF và toàn bộ lịch sử thao tác vẫn được lưu trữ để tra soát.',
                'Chỉ Quản trị viên có thể khôi phục lại hóa đơn này.',
              ]}
            />
            <Form<SoftDeleteFormValues> form={deleteForm} layout="vertical">
              <Form.Item
                label="Lý do xóa (bắt buộc)"
                name="reason"
                rules={[
                  { required: true, message: 'Vui lòng nhập lý do xóa hóa đơn' },
                  { whitespace: true, message: 'Lý do không được để trống' },
                  { max: 1000, message: 'Tối đa 1000 ký tự' },
                ]}
              >
                <Input.TextArea rows={3} placeholder="Ví dụ: Hóa đơn nhập nhầm kỳ kế toán tháng 11/2026" />
              </Form.Item>
            </Form>
          </Space>
        )}
      </Modal>
    </Space>
  );
}
