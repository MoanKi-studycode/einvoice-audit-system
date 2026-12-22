import { useEffect, useMemo, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeftOutlined,
  CloseOutlined,
  CloudUploadOutlined,
  DeleteOutlined,
  DownloadOutlined,
  EditOutlined,
  EyeOutlined,
  FilePdfOutlined,
  FileZipOutlined,
  FileTextOutlined,
  ReloadOutlined,
  SafetyCertificateOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  DatePicker,
  Descriptions,
  Form,
  Input,
  Select,
  InputNumber,
  Modal,
  Row,
  Space,
  Spin,
  Table,
  Tag,
  Typography,
  Upload,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import dayjs, { type Dayjs } from 'dayjs';
import { invoicesApi } from '../../api/endpoints/invoices';
import { ActionImpact, DangerModalTitle } from '../../components/ActionImpact';
import { MaskedField } from '../../components/MaskedField';
import {
  AuditCheckStatusBadge,
  AuditStatusBadge,
  DirectionBadge,
  LifecycleStatusBadge,
  getAuditCheckLabel,
} from '../../components/StatusBadge';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import { useAuth } from '../../context/AuthContext';
import { AuditHistoryCard } from './AuditHistoryCard';
import { PaymentConfirmationModal } from './PaymentConfirmationModal';
import { PAYMENT_CONFIRMATION_LABELS } from './paymentConfirmationLabels';
import type {
  AuditCheckDto,
  InvoiceFileDto,
  InvoiceFileType,
  InvoiceItemDto,
  ManualKeyRequest,
  PaymentConfirmationDto,
  PaymentMethodKind,
} from '../../types';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';
import {
  formatAuditDetailEntries,
  translateAuditCheckMessage,
} from '../../utils/auditMessageTranslator';
import {
  formatCurrency,
  formatDate,
  formatDateTimeVn,
  formatExchangeRate,
  formatFileSize,
  isDomesticCurrency,
  formatNumber,
  triggerBlobDownload,
} from '../../utils/format';

interface ManualKeyFormValues {
  sellerTaxCode: string;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: Dayjs;
  totalAmount: number;
  sellerName?: string;
  lookupCode?: string;
}

interface SoftDeleteFormValues {
  reason: string;
}

function getCardBorderColor(status: AuditCheckDto['status']): string {
  switch (status) {
    case 'PASS':
      return '#b7eb8f';
    case 'FAIL':
      return '#ffa39e';
    case 'WARNING':
      return '#ffe58f';
    case 'UNVERIFIED_EXTERNAL':
      return '#ffd591';
  }
}

const PAYMENT_METHOD_TAGS: Record<Exclude<PaymentMethodKind, 'UNKNOWN'>, { color: string; label: string }> = {
  CASH: { color: 'orange', label: 'Tiền mặt' },
  NON_CASH: { color: 'green', label: 'Không dùng tiền mặt' },
  MIXED: { color: 'default', label: 'Chưa rõ cách trả thực tế' },
};

function renderPaymentMethod(value: string | null, kind: PaymentMethodKind) {
  if (!value) {
    return 'Chưa có dữ liệu';
  }

  const tag = kind === 'UNKNOWN' ? null : PAYMENT_METHOD_TAGS[kind];
  return (
    <Space size={8} wrap>
      {value}
      {tag && <Tag color={tag.color}>{tag.label}</Tag>}
    </Space>
  );
}

function renderPaymentConfirmation(confirmation: PaymentConfirmationDto | null) {
  const current = confirmation ?? null;
  const tag = PAYMENT_CONFIRMATION_LABELS[current?.status ?? 'UNVERIFIED'];
  return (
    <Space direction="vertical" size={2}>
      <Tag color={tag.color}>{tag.label}</Tag>
      {current?.reference && <Typography.Text>Chứng từ: {current.reference}</Typography.Text>}
      {current?.paymentDate && <Typography.Text>Ngày thanh toán: {formatDate(current.paymentDate)}</Typography.Text>}
      {current?.note && <Typography.Text type="secondary">Ghi chú: {current.note}</Typography.Text>}
      {current?.confirmedAt && (
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          Xác nhận bởi {current.confirmedByName ?? 'không rõ'} lúc {formatDateTimeVn(current.confirmedAt)}
        </Typography.Text>
      )}
    </Space>
  );
}

export function InvoiceDetailPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { canWrite, canAccessRawFiles } = useAuth();

  const [manualForm] = Form.useForm<ManualKeyFormValues>();
  const [deleteForm] = Form.useForm<SoftDeleteFormValues>();
  const [deleteModalOpen, setDeleteModalOpen] = useState(false);
  const [paymentConfirmationOpen, setPaymentConfirmationOpen] = useState(false);
  const [downloadingFileId, setDownloadingFileId] = useState<string | null>(null);
  const [pdfPreviewOpen, setPdfPreviewOpen] = useState(false);
  const [pdfPreviewUrl, setPdfPreviewUrl] = useState<string | null>(null);
  const [pdfPreviewFile, setPdfPreviewFile] = useState<InvoiceFileDto | null>(null);
  const [pdfPreviewLoading, setPdfPreviewLoading] = useState(false);
  const [pdfPreviewError, setPdfPreviewError] = useState<string | null>(null);
  const [itemSearch, setItemSearch] = useState('');
  const [itemVatRate, setItemVatRate] = useState<string | undefined>(undefined);
  const [fileSearch, setFileSearch] = useState('');
  const [fileType, setFileType] = useState<InvoiceFileType | undefined>(undefined);

  useEffect(() => {
    return () => {
      if (pdfPreviewUrl) {
        window.URL.revokeObjectURL(pdfPreviewUrl);
      }
    };
  }, [pdfPreviewUrl]);

  useEffect(() => {
    setPdfPreviewOpen(false);
    setPdfPreviewFile(null);
    setPdfPreviewError(null);
    setPdfPreviewUrl(null);
  }, [id]);

  const { data: invoice, isLoading } = useQuery({
    queryKey: ['invoice', id],
    queryFn: () => invoicesApi.getById(id!),
    enabled: Boolean(id),
  });

  useEffect(() => {
    if (invoice) {
      manualForm.setFieldsValue({
        sellerTaxCode: invoice.sellerTaxCode === 'UNKNOWN' ? '' : invoice.sellerTaxCode,
        templateCode: invoice.templateCode === '0' ? '1' : invoice.templateCode,
        serialCode: invoice.serialCode === 'MANUAL' ? '' : invoice.serialCode,
        invoiceNumber: invoice.invoiceNumber.startsWith('MR-') ? '' : invoice.invoiceNumber,
        issueDate: dayjs(invoice.issueDate),
        totalAmount: invoice.totalAmount,
        sellerName: invoice.sellerName,
        lookupCode: invoice.lookupCode ?? undefined,
      });
    }
  }, [invoice, manualForm]);

  const items = invoice?.items;
  const vatRateOptions = useMemo(
    () =>
      Array.from(new Set((items ?? []).map((item) => item.vatRate).filter((v): v is string => Boolean(v))))
        .sort((a, b) => a.localeCompare(b, 'vi'))
        .map((value) => ({ value, label: `Thuế suất ${value}` })),
    [items],
  );
  const filteredItems = useMemo(
    () =>
      (items ?? []).filter(
        (item) =>
          matchesSearch(itemSearch, item.itemName, item.itemCode) && matchesOption(itemVatRate, item.vatRate ?? undefined),
      ),
    [items, itemSearch, itemVatRate],
  );
  const isFilteringItems = itemSearch.trim().length > 0 || itemVatRate !== undefined;
  const files = invoice?.files;
  const filteredFiles = useMemo(
    () =>
      (files ?? []).filter(
        (file) =>
          matchesSearch(fileSearch, file.originalFilename, file.uploadedBy) && matchesOption(fileType, file.fileType),
      ),
    [files, fileSearch, fileType],
  );

  const retryMutation = useMutation({
    mutationFn: () => invoicesApi.retryChecks(id!),
    onSuccess: (updated) => {
      queryClient.setQueryData(['invoice', id], updated);
      void queryClient.invalidateQueries({ queryKey: ['invoice-audit-history', id] });
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      message.success('Đã chạy lại kiểm tra xác minh hóa đơn.');
    },
  });

  const attachXmlMutation = useMutation({
    mutationFn: (file: File) => invoicesApi.attachXml(id!, file),
    onSuccess: (updated) => {
      queryClient.setQueryData(['invoice', id], updated);
      void queryClient.invalidateQueries({ queryKey: ['invoice-audit-history', id] });
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      message.success('Đã đính kèm tệp XML gốc và hoàn tất kiểm tra hóa đơn.');
    },
  });

  const manualKeyMutation = useMutation({
    mutationFn: (payload: ManualKeyRequest) => invoicesApi.updateManualKey(id!, payload),
    onSuccess: (updated) => {
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      if (updated.id !== id) {
        message.success('Đã tự động ghép cặp với hóa đơn XML hiện hữu!');
        navigate(`/invoices/${updated.id}`, { replace: true });
      } else {
        queryClient.setQueryData(['invoice', id], updated);
        void queryClient.invalidateQueries({ queryKey: ['invoice-audit-history', id] });
        message.success('Đã cập nhật khóa hóa đơn thủ công.');
      }
    },
  });

  const softDeleteMutation = useMutation({
    mutationFn: (reason: string) => invoicesApi.softDelete(id!, { reason }),
    onSuccess: () => {
      message.success('Đã xóa hóa đơn.');
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      navigate('/invoices', { replace: true });
    },
  });

  const evidencePackMutation = useMutation({
    mutationFn: () => invoicesApi.exportEvidencePack(id!),
    onSuccess: (file) => {
      triggerBlobDownload(file.blob, file.filename);
      message.success('Đã xuất hồ sơ chứng cứ.');
    },
  });

  const handleDownloadFile = async (file: InvoiceFileDto) => {
    if (!id) {
      return;
    }
    setDownloadingFileId(file.id);
    try {
      const downloaded = await invoicesApi.downloadFile(id, file.id, file.originalFilename);
      triggerBlobDownload(downloaded.blob, downloaded.filename);
    } finally {
      setDownloadingFileId(null);
    }
  };

  const handleClosePdfPreview = () => {
    setPdfPreviewOpen(false);
    setPdfPreviewError(null);
    setPdfPreviewFile(null);
    setPdfPreviewUrl(null);
  };

  const handleOpenPdfPreview = async (targetFile: InvoiceFileDto) => {
    if (!id) {
      return;
    }
    if (pdfPreviewOpen && pdfPreviewFile?.id === targetFile.id && pdfPreviewUrl) {
      handleClosePdfPreview();
      return;
    }

    setPdfPreviewOpen(true);
    setPdfPreviewFile(targetFile);
    setPdfPreviewError(null);
    setPdfPreviewLoading(true);
    try {
      const downloaded = await invoicesApi.downloadFile(id, targetFile.id, targetFile.originalFilename);
      const pdfBlob =
        downloaded.blob.type === 'application/pdf'
          ? downloaded.blob
          : new Blob([downloaded.blob], { type: 'application/pdf' });
      const nextUrl = window.URL.createObjectURL(pdfBlob);
      setPdfPreviewUrl(nextUrl);
    } catch {
      setPdfPreviewUrl(null);
      setPdfPreviewError('Không thể tải bản xem trước PDF. Vui lòng thử lại hoặc tải tệp gốc về máy.');
    } finally {
      setPdfPreviewLoading(false);
    }
  };

  const handleManualKeySubmit = (values: ManualKeyFormValues) => {
    const payload: ManualKeyRequest = {
      sellerTaxCode: values.sellerTaxCode.trim(),
      templateCode: values.templateCode.trim(),
      serialCode: values.serialCode.trim(),
      invoiceNumber: values.invoiceNumber.trim(),
      issueDate: values.issueDate.format('YYYY-MM-DD'),
      totalAmount: values.totalAmount,
      sellerName: values.sellerName?.trim() || null,
      lookupCode: values.lookupCode?.trim() || null,
    };
    manualKeyMutation.mutate(payload);
  };

  const handleConfirmDelete = async () => {
    const values = await deleteForm.validateFields();
    softDeleteMutation.mutate(values.reason.trim());
  };

  if (isLoading || !invoice) {
    return (
      <div style={{ padding: 64, textAlign: 'center' }}>
        <Spin size="large" tip="Đang tải chi tiết hóa đơn..." />
      </div>
    );
  }

  const hasXml = invoice.files.some((f) => f.fileType === 'XML');
  const isForeignCurrency = !isDomesticCurrency(invoice.currencyCode);
  const renderAmountWithVnd = (originalAmount: number, vndAmount: number | null) =>
    isForeignCurrency ? (
      <Space direction="vertical" size={0}>
        <span>{formatCurrency(originalAmount, invoice.currencyCode)}</span>
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          {vndAmount !== null ? `≈ ${formatCurrency(vndAmount)}` : 'Chưa quy đổi (thiếu tỷ giá)'}
        </Typography.Text>
      </Space>
    ) : (
      formatCurrency(originalAmount, invoice.currencyCode)
    );
  const latestPdfFile =
    invoice.files
      .filter((f) => f.fileType === 'PDF')
      .sort((a, b) => dayjs(b.uploadedAt).valueOf() - dayjs(a.uploadedAt).valueOf())[0] ?? null;
  const hasUnverifiedExternal = invoice.auditChecks.some((c) => c.status === 'UNVERIFIED_EXTERNAL');
  const showManualReviewForm = canWrite && invoice.auditStatus === 'MANUAL_REVIEW';

  const itemColumns: ColumnsType<InvoiceItemDto> = [
    { title: 'STT', dataIndex: 'lineNo', key: 'lineNo', width: 60, align: 'center' },
    { title: 'Mã hàng', dataIndex: 'itemCode', key: 'itemCode', width: 110, render: (v: string | null) => v || '—' },
    { title: 'Tên hàng hóa, dịch vụ', dataIndex: 'itemName', key: 'itemName' },
    { title: 'ĐVT', dataIndex: 'unit', key: 'unit', width: 85, render: (v: string | null) => v || '—' },
    {
      title: 'Số lượng',
      dataIndex: 'quantity',
      key: 'quantity',
      align: 'right',
      width: 100,
      render: (v: number) => formatNumber(v),
    },
    {
      title: 'Đơn giá',
      dataIndex: 'unitPrice',
      key: 'unitPrice',
      align: 'right',
      width: 130,
      render: (v: number) => formatCurrency(v, invoice.currencyCode),
    },
    {
      title: 'Chiết khấu',
      dataIndex: 'discountAmount',
      key: 'discountAmount',
      align: 'right',
      width: 115,
      render: (v: number) => formatCurrency(v, invoice.currencyCode),
    },
    {
      title: 'Thuế suất',
      dataIndex: 'vatRate',
      key: 'vatRate',
      width: 90,
      align: 'center',
      render: (v: string | null) => v || '—',
    },
    {
      title: 'Tiền thuế',
      dataIndex: 'vatAmount',
      key: 'vatAmount',
      align: 'right',
      width: 120,
      render: (v: number) => formatCurrency(v, invoice.currencyCode),
    },
    {
      title: 'Thành tiền',
      dataIndex: 'lineTotal',
      key: 'lineTotal',
      align: 'right',
      width: 140,
      render: (v: number) => <Typography.Text strong>{formatCurrency(v, invoice.currencyCode)}</Typography.Text>,
    },
  ];

  const fileColumns: ColumnsType<InvoiceFileDto> = [
    {
      title: 'Loại tệp',
      dataIndex: 'fileType',
      key: 'fileType',
      width: 90,
      render: (t: InvoiceFileDto['fileType']) =>
        t === 'XML' ? (
          <Tag color="blue" icon={<FileTextOutlined />}>
            XML
          </Tag>
        ) : (
          <Tag color="volcano" icon={<FilePdfOutlined />}>
            PDF
          </Tag>
        ),
    },
    { title: 'Tên tệp gốc', dataIndex: 'originalFilename', key: 'originalFilename' },
    {
      title: 'Dung lượng',
      dataIndex: 'fileSizeBytes',
      key: 'fileSizeBytes',
      width: 110,
      render: (size: number) => formatFileSize(size),
    },
    {
      title: 'Mã toàn vẹn tệp',
      dataIndex: 'sha256Hash',
      key: 'sha256Hash',
      render: (hash: string) => <Typography.Text code>{hash.slice(0, 20)}...</Typography.Text>,
    },
    {
      title: 'Thời gian tải lên',
      dataIndex: 'uploadedAt',
      key: 'uploadedAt',
      width: 185,
      render: (ts: string) => formatDateTimeVn(ts),
    },
    ...(canAccessRawFiles
      ? [
        {
          title: 'Thao tác',
          key: 'download',
          width: 220,
          render: (_: unknown, record: InvoiceFileDto) => (
            <Space size="small">
              {record.fileType === 'PDF' && (
                <Button
                  size="small"
                  icon={<EyeOutlined />}
                  loading={pdfPreviewLoading && pdfPreviewFile?.id === record.id}
                  onClick={() => void handleOpenPdfPreview(record)}
                >
                  {pdfPreviewOpen && pdfPreviewFile?.id === record.id ? 'Đóng' : 'Xem trước'}
                </Button>
              )}
              <Button
                type="primary"
                ghost
                size="small"
                icon={<DownloadOutlined />}
                loading={downloadingFileId === record.id}
                onClick={() => void handleDownloadFile(record)}
              >
                Tải tệp gốc
              </Button>
            </Space>
          ),
        },
        ]
      : []),
  ];

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Space style={{ justifyContent: 'space-between', width: '100%' }} wrap>
        <Space wrap>
          <Button icon={<ArrowLeftOutlined />} onClick={() => navigate('/invoices')}>
            Quay lại danh sách
          </Button>
          <Typography.Title level={4} style={{ margin: 0 }}>
            Hóa đơn {invoice.templateCode}
            {invoice.serialCode} — {invoice.invoiceNumber}
          </Typography.Title>
          <DirectionBadge direction={invoice.direction} />
          <AuditStatusBadge status={invoice.auditStatus} />
          <LifecycleStatusBadge status={invoice.lifecycleStatus} />
        </Space>

        <Space wrap>
          {canAccessRawFiles && latestPdfFile && (
            <Button
              type={pdfPreviewOpen ? 'default' : 'primary'}
              ghost={!pdfPreviewOpen}
              icon={pdfPreviewOpen ? <CloseOutlined /> : <EyeOutlined />}
              loading={pdfPreviewLoading}
              onClick={() =>
                pdfPreviewOpen ? handleClosePdfPreview() : void handleOpenPdfPreview(latestPdfFile)
              }
            >
              {pdfPreviewOpen ? 'Đóng xem trước PDF' : 'Xem trước PDF'}
            </Button>
          )}
          {canAccessRawFiles && hasXml && (
            <Button
              icon={<FileZipOutlined />}
              loading={evidencePackMutation.isPending}
              onClick={() => evidencePackMutation.mutate()}
            >
              Xuất hồ sơ chứng cứ
            </Button>
          )}
          {canWrite && hasXml && (
            <Button
              type={hasUnverifiedExternal ? 'primary' : 'default'}
              icon={<ReloadOutlined />}
              loading={retryMutation.isPending}
              onClick={() => retryMutation.mutate()}
            >
              Kiểm tra lại (MST / Chứng thư số)
            </Button>
          )}
          {canWrite && (
            <Button danger icon={<DeleteOutlined />} onClick={() => setDeleteModalOpen(true)}>
              Xóa hóa đơn
            </Button>
          )}
        </Space>
      </Space>

      {invoice.lookupPortalHint && (
        <Alert
          type={invoice.auditStatus === 'MANUAL_REVIEW' ? 'warning' : 'info'}
          showIcon
          message={invoice.auditStatus === 'MANUAL_REVIEW' ? 'Cần nhập khóa hóa đơn thủ công' : 'Đang chờ tệp XML gốc'}
          description={invoice.lookupPortalHint}
        />
      )}

      {canWrite && !hasXml && (
        <Card
          title={
            <Space>
              <CloudUploadOutlined />
              <span>Đính kèm tệp XML gốc để kiểm tra hóa đơn</span>
            </Space>
          }
          size="small"
        >
          <Upload
            accept=".xml"
            maxCount={1}
            showUploadList={false}
            beforeUpload={(file) => {
              attachXmlMutation.mutate(file);
              return false;
            }}
          >
            <Button type="primary" icon={<CloudUploadOutlined />} loading={attachXmlMutation.isPending}>
              Chọn tệp .xml để đính kèm &amp; xác thực
            </Button>
          </Upload>
        </Card>
      )}

      {showManualReviewForm && (
        <Row gutter={[16, 16]} align="stretch">
          {pdfPreviewOpen && latestPdfFile && (
            <Col xs={24} xl={12}>
              <Card
                title={
                  <Space>
                    <FilePdfOutlined style={{ color: '#fa541c' }} />
                    <span>Xem trước PDF: {pdfPreviewFile?.originalFilename ?? latestPdfFile.originalFilename}</span>
                  </Space>
                }
                extra={
                  <Space size="small">
                    {pdfPreviewUrl && (
                      <Button size="small" href={pdfPreviewUrl} target="_blank" rel="noopener noreferrer">
                        Mở tab mới
                      </Button>
                    )}
                    <Button size="small" icon={<CloseOutlined />} onClick={handleClosePdfPreview}>
                      Đóng
                    </Button>
                  </Space>
                }
                style={{ height: '100%' }}
              >
                {pdfPreviewLoading ? (
                  <div style={{ padding: 64, textAlign: 'center' }}>
                    <Spin tip="Đang tải tệp PDF..." />
                  </div>
                ) : pdfPreviewError ? (
                  <Alert type="error" showIcon message={pdfPreviewError} />
                ) : pdfPreviewUrl ? (
                  <iframe
                    src={pdfPreviewUrl}
                    title={`Xem trước PDF ${pdfPreviewFile?.originalFilename ?? latestPdfFile.originalFilename}`}
                    style={{ width: '100%', height: 600, border: '1px solid #f0f0f0', borderRadius: 6 }}
                  />
                ) : null}
              </Card>
            </Col>
          )}
          <Col xs={24} xl={pdfPreviewOpen && latestPdfFile ? 12 : 24}>
            <Card
              title={
                <Space>
                  <EditOutlined />
                  <span>Nhập khóa hóa đơn thủ công (PDF scan không đọc được chữ)</span>
                </Space>
              }
              extra={
                latestPdfFile && !pdfPreviewOpen ? (
                  <Button
                    type="primary"
                    ghost
                    size="small"
                    icon={<EyeOutlined />}
                    loading={pdfPreviewLoading}
                    onClick={() => void handleOpenPdfPreview(latestPdfFile)}
                  >
                    Xem trước PDF để đối chiếu
                  </Button>
                ) : undefined
              }
              style={{ height: '100%' }}
            >
              <Form<ManualKeyFormValues> form={manualForm} layout="vertical" onFinish={handleManualKeySubmit}>
                <Row gutter={16}>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item
                      label="MST người bán"
                      name="sellerTaxCode"
                      rules={[{ required: true, message: 'Vui lòng nhập MST người bán' }]}
                    >
                      <Input placeholder="VD: 099000000243" />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 4}>
                    <Form.Item
                      label="Mẫu số"
                      name="templateCode"
                      rules={[{ required: true, message: 'Nhập mẫu số' }]}
                    >
                      <Input placeholder="VD: 1 hoặc 2" />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item
                      label="Ký hiệu"
                      name="serialCode"
                      rules={[{ required: true, message: 'Nhập ký hiệu' }]}
                    >
                      <Input placeholder="VD: C26MGL" />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 8}>
                    <Form.Item
                      label="Số hóa đơn"
                      name="invoiceNumber"
                      rules={[{ required: true, message: 'Nhập số hóa đơn' }]}
                    >
                      <Input placeholder="VD: 00090913" />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item
                      label="Ngày lập hóa đơn"
                      name="issueDate"
                      rules={[{ required: true, message: 'Chọn ngày lập' }]}
                    >
                      <DatePicker format="DD/MM/YYYY" style={{ width: '100%' }} />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item
                      label="Tổng tiền thanh toán (VND)"
                      name="totalAmount"
                      rules={[{ required: true, message: 'Nhập tổng tiền' }]}
                    >
                      <InputNumber<number> min={0} style={{ width: '100%' }} />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item label="Tên người bán" name="sellerName">
                      <Input placeholder="Tên đơn vị bán hàng" />
                    </Form.Item>
                  </Col>
                  <Col xs={24} sm={12} md={pdfPreviewOpen ? 12 : 6}>
                    <Form.Item label="Mã tra cứu (nếu có)" name="lookupCode">
                      <Input placeholder="Mã tra cứu" />
                    </Form.Item>
                  </Col>
                </Row>
                <Button type="primary" htmlType="submit" loading={manualKeyMutation.isPending}>
                  Lưu khóa thủ công &amp; Tự động ghép cặp
                </Button>
              </Form>
            </Card>
          </Col>
        </Row>
      )}

      {!showManualReviewForm && pdfPreviewOpen && latestPdfFile && (
        <Card
          title={
            <Space>
              <FilePdfOutlined style={{ color: '#fa541c' }} />
              <span>Xem trước bản thể hiện PDF: {pdfPreviewFile?.originalFilename ?? latestPdfFile.originalFilename}</span>
            </Space>
          }
          extra={
            <Space size="small">
              {pdfPreviewUrl && (
                <Button size="small" href={pdfPreviewUrl} target="_blank" rel="noopener noreferrer">
                  Mở tab mới
                </Button>
              )}
              <Button size="small" icon={<CloseOutlined />} onClick={handleClosePdfPreview}>
                Đóng xem trước
              </Button>
            </Space>
          }
        >
          {pdfPreviewLoading ? (
            <div style={{ padding: 64, textAlign: 'center' }}>
              <Spin tip="Đang tải tệp PDF..." />
            </div>
          ) : pdfPreviewError ? (
            <Alert type="error" showIcon message={pdfPreviewError} />
          ) : pdfPreviewUrl ? (
            <iframe
              src={pdfPreviewUrl}
              title={`Xem trước PDF ${pdfPreviewFile?.originalFilename ?? latestPdfFile.originalFilename}`}
              style={{ width: '100%', height: 680, border: '1px solid #f0f0f0', borderRadius: 6 }}
            />
          ) : null}
        </Card>
      )}

      <Card
        title={
          <Space>
            <SafetyCertificateOutlined />
            <span>Kết quả kiểm tra hóa đơn &amp; Đối chiếu PDF</span>
          </Space>
        }
      >
        <Row gutter={[16, 16]}>
          {invoice.auditChecks.map((check) => {
            const detailEntries = formatAuditDetailEntries(check.detailsJson);
            const displayMessage = translateAuditCheckMessage(check);
            return (
              <Col xs={24} md={12} xl={8} key={check.id}>
                <Card
                  size="small"
                  style={{ height: '100%', borderColor: getCardBorderColor(check.status) }}
                  title={getAuditCheckLabel(check.checkCode)}
                  extra={<AuditCheckStatusBadge status={check.status} />}
                >
                  <Space direction="vertical" size="small" style={{ width: '100%' }}>
                    <Typography.Text>{displayMessage}</Typography.Text>
                    <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                      Kiểm tra lúc: {formatDateTimeVn(check.checkedAt)}
                    </Typography.Text>

                    {detailEntries.length > 0 && (
                      <div
                        style={{
                          background: '#fafafa',
                          padding: 8,
                          borderRadius: 6,
                          fontSize: 12,
                          maxHeight: 160,
                          overflowY: 'auto',
                        }}
                      >
                        {detailEntries.map((entry) => (
                          <div key={entry.key} style={{ wordBreak: 'break-word' }}>
                            <Typography.Text type="secondary">{entry.label}: </Typography.Text>
                            {entry.isCode ? (
                              <Typography.Text code style={{ fontSize: 11 }}>
                                {entry.value}
                              </Typography.Text>
                            ) : (
                              <Typography.Text style={{ fontSize: 12 }}>{entry.value}</Typography.Text>
                            )}
                          </div>
                        ))}
                      </div>
                    )}

                    {canWrite && check.status === 'UNVERIFIED_EXTERNAL' && hasXml && (
                      <Button
                        size="small"
                        type="primary"
                        icon={<ReloadOutlined />}
                        loading={retryMutation.isPending}
                        onClick={() => retryMutation.mutate()}
                      >
                        Thử lại xác minh
                      </Button>
                    )}
                  </Space>
                </Card>
              </Col>
            );
          })}
        </Row>
      </Card>

      <AuditHistoryCard invoiceId={invoice.id} />

      <PaymentConfirmationModal
        open={paymentConfirmationOpen}
        invoiceIds={[invoice.id]}
        current={invoice.paymentConfirmation}
        onClose={() => setPaymentConfirmationOpen(false)}
      />

      {isForeignCurrency && invoice.totalAmountVnd === null && (
        <Alert
          type="warning"
          showIcon
          message={`Hóa đơn ghi bằng ngoại tệ ${invoice.currencyCode} nhưng thiếu tỷ giá hợp lệ`}
          description="Thẻ <TGia> trống hoặc nhỏ hơn hay bằng 0 nên hệ thống chưa quy đổi được sang VND. Hóa đơn này đang được loại khỏi tổng tiền ở Danh sách, Báo cáo và Bảng kê Excel cho đến khi có tệp XML có tỷ giá đúng."
        />
      )}

      <Card title="Thông tin chung hóa đơn">
        <Descriptions bordered size="small" column={{ xs: 1, sm: 2, lg: 3 }}>
          <Descriptions.Item label="Loại hóa đơn">{invoice.invoiceType || '—'}</Descriptions.Item>
          <Descriptions.Item label="Mẫu số / Ký hiệu / Số">
            {invoice.templateCode} / {invoice.serialCode} / {invoice.invoiceNumber}
          </Descriptions.Item>
          <Descriptions.Item label="Ngày lập">{formatDate(invoice.issueDate)}</Descriptions.Item>
          <Descriptions.Item label="Thời điểm ký">{formatDateTimeVn(invoice.signingTime)}</Descriptions.Item>
          <Descriptions.Item label="Mã của CQT">{invoice.mccqt || '—'}</Descriptions.Item>
          <Descriptions.Item label="Mã tra cứu">{invoice.lookupCode || '—'}</Descriptions.Item>

          <Descriptions.Item label="Tên người bán" span={2}>
            <Typography.Text strong>{invoice.sellerName}</Typography.Text>
          </Descriptions.Item>
          <Descriptions.Item label="MST người bán">
            <MaskedField value={invoice.sellerTaxCode} />
          </Descriptions.Item>
          <Descriptions.Item label="Địa chỉ người bán" span={2}>
            {invoice.sellerAddress || '—'}
          </Descriptions.Item>
          <Descriptions.Item label="Tài khoản ngân hàng">
            <MaskedField value={invoice.sellerBankAccount} />
          </Descriptions.Item>

          <Descriptions.Item label="Tên người mua" span={2}>
            {invoice.buyerName || '—'}
          </Descriptions.Item>
          <Descriptions.Item label="MST người mua">
            <MaskedField value={invoice.buyerTaxCode} />
          </Descriptions.Item>
          <Descriptions.Item label="Địa chỉ người mua" span={3}>
            {invoice.buyerAddress || '—'}
          </Descriptions.Item>

          <Descriptions.Item label="Loại tiền (DVTTe)">{invoice.currencyCode}</Descriptions.Item>
          <Descriptions.Item label="Tỷ giá (TGia)">
            {isForeignCurrency ? formatExchangeRate(invoice.exchangeRate) : '1 (VND)'}
          </Descriptions.Item>
          <Descriptions.Item label="Cách quy đổi">
            {isForeignCurrency
              ? 'Nguyên tệ × Tỷ giá, làm tròn đến đồng'
              : 'Không cần quy đổi'}
          </Descriptions.Item>
          <Descriptions.Item label="Hình thức ghi trên hóa đơn" span={invoice.direction === 'INPUT' ? 1 : 3}>
            {renderPaymentMethod(invoice.paymentMethod, invoice.paymentMethodKind)}
          </Descriptions.Item>
          {invoice.direction === 'INPUT' && (
            <Descriptions.Item label="Xác nhận của kế toán" span={2}>
              <Space align="start" wrap>
                {renderPaymentConfirmation(invoice.paymentConfirmation)}
                {canWrite && (
                  <Button size="small" icon={<EditOutlined />} onClick={() => setPaymentConfirmationOpen(true)}>
                    Cập nhật chứng từ
                  </Button>
                )}
              </Space>
            </Descriptions.Item>
          )}

          <Descriptions.Item label="Tiền chưa thuế">
            {renderAmountWithVnd(invoice.totalBeforeTax, invoice.totalBeforeTaxVnd)}
          </Descriptions.Item>
          <Descriptions.Item label="Chiết khấu">
            {renderAmountWithVnd(invoice.totalDiscount, invoice.totalDiscountVnd)}
          </Descriptions.Item>
          <Descriptions.Item label="Tiền thuế GTGT">
            {renderAmountWithVnd(invoice.totalVat, invoice.totalVatVnd)}
          </Descriptions.Item>
          <Descriptions.Item label="Tổng tiền thanh toán" span={3}>
            <Space direction="vertical" size={0}>
              <Typography.Text strong style={{ fontSize: 16, color: '#1677ff' }}>
                {formatCurrency(invoice.totalAmount, invoice.currencyCode)}
              </Typography.Text>
              {isForeignCurrency && invoice.totalAmountVnd !== null && (
                <Typography.Text strong>Quy đổi: {formatCurrency(invoice.totalAmountVnd)}</Typography.Text>
              )}
            </Space>
          </Descriptions.Item>
        </Descriptions>
      </Card>

      <Card title={`Chi tiết hàng hóa, dịch vụ (${invoice.items.length} dòng)`}>
        <TableToolbar
          searchValue={itemSearch}
          onSearchChange={setItemSearch}
          searchPlaceholder="Tìm tên hoặc mã hàng hóa"
          hasActiveFilters={itemVatRate !== undefined}
          onReset={() => {
            setItemSearch('');
            setItemVatRate(undefined);
          }}
          shownCount={filteredItems.length}
          totalCount={invoice.items.length}
          filters={
            <Select<string>
              allowClear
              placeholder="Mọi thuế suất"
              options={vatRateOptions}
              value={itemVatRate}
              onChange={setItemVatRate}
              disabled={vatRateOptions.length === 0}
              style={{ width: 170 }}
            />
          }
        />
        <Table<InvoiceItemDto>
          rowKey="id"
          columns={itemColumns}
          dataSource={filteredItems}
          pagination={filteredItems.length > 50 ? { pageSize: 50 } : false}
          size="small"
          scroll={{ x: 960 }}
          locale={{
            emptyText: filteredEmptyText(
              isFilteringItems,
              'Chưa có dữ liệu chi tiết hàng hóa (cần tệp XML gốc).',
            ),
          }}
        />
      </Card>

      <Card title={`Tệp lưu trữ gốc (${invoice.files.length} tệp)`}>
        <TableToolbar
          searchValue={fileSearch}
          onSearchChange={setFileSearch}
          searchPlaceholder="Tìm theo tên tệp hoặc người tải lên"
          hasActiveFilters={fileType !== undefined}
          onReset={() => {
            setFileSearch('');
            setFileType(undefined);
          }}
          shownCount={filteredFiles.length}
          totalCount={invoice.files.length}
          filters={
            <Select<InvoiceFileType>
              allowClear
              placeholder="Mọi loại tệp"
              options={[
                { value: 'XML', label: 'Tệp XML gốc' },
                { value: 'PDF', label: 'Tệp PDF' },
              ]}
              value={fileType}
              onChange={setFileType}
              style={{ width: 160 }}
            />
          }
        />
        {!canAccessRawFiles && (
          <Alert
            type="info"
            showIcon
            style={{ marginBottom: 12 }}
            message="Tệp XML/PDF gốc chỉ dành cho Kế toán và Quản trị viên"
            description="Tệp gốc chứa MST cá nhân (CCCD 12 số) và số tài khoản ngân hàng chưa được che, nên vai trò Quản lý chỉ xem được thông tin tệp, không tải hoặc xem trước nội dung tệp."
          />
        )}
        <Table<InvoiceFileDto>
          rowKey="id"
          columns={fileColumns}
          dataSource={filteredFiles}
          pagination={false}
          size="small"
          scroll={{ x: 800 }}
          locale={{
            emptyText: filteredEmptyText(
              fileSearch.trim().length > 0 || fileType !== undefined,
              'Hóa đơn chưa có tệp lưu trữ nào.',
            ),
          }}
        />
      </Card>

      <Modal
        title={<DangerModalTitle>Xóa hóa đơn</DangerModalTitle>}
        open={deleteModalOpen}
        okText="Xóa hóa đơn"
        okButtonProps={{ danger: true, loading: softDeleteMutation.isPending }}
        cancelText="Hủy"
        onOk={() => void handleConfirmDelete()}
        onCancel={() => {
          setDeleteModalOpen(false);
          deleteForm.resetFields();
        }}
      >
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          <ActionImpact
            tone="danger"
            target={`${invoice.templateCode}${invoice.serialCode} — ${invoice.invoiceNumber} (${invoice.sellerName})`}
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
              ]}
            >
              <Input.TextArea rows={3} placeholder="Ví dụ: Hóa đơn nhập nhầm kỳ hoặc sai chiều Đầu vào / Đầu ra" />
            </Form.Item>
          </Form>
        </Space>
      </Modal>
    </Space>
  );
}
