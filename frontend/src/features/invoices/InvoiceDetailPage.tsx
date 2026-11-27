import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeftOutlined,
  CloudUploadOutlined,
  DeleteOutlined,
  DownloadOutlined,
  EditOutlined,
  FilePdfOutlined,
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
import { MaskedField } from '../../components/MaskedField';
import {
  AuditCheckStatusBadge,
  AuditStatusBadge,
  DirectionBadge,
  LifecycleStatusBadge,
  getAuditCheckLabel,
} from '../../components/StatusBadge';
import { useAuth } from '../../context/AuthContext';
import type { AuditCheckDto, InvoiceFileDto, InvoiceItemDto, ManualKeyRequest } from '../../types';
import {
  formatCurrency,
  formatDate,
  formatDateTimeVn,
  formatFileSize,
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

function parseDetailsObject(detailsJson: string | null): Record<string, string> | null {
  if (!detailsJson) {
    return null;
  }
  try {
    const parsed = JSON.parse(detailsJson) as Record<string, unknown>;
    const entries: Record<string, string> = {};
    for (const [k, v] of Object.entries(parsed)) {
      if (v !== null && v !== undefined && String(v).trim() !== '') {
        entries[k] = String(v);
      }
    }
    return Object.keys(entries).length > 0 ? entries : null;
  } catch {
    return null;
  }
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

export function InvoiceDetailPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { canWrite } = useAuth();

  const [manualForm] = Form.useForm<ManualKeyFormValues>();
  const [deleteForm] = Form.useForm<SoftDeleteFormValues>();
  const [deleteModalOpen, setDeleteModalOpen] = useState(false);
  const [downloadingFileId, setDownloadingFileId] = useState<string | null>(null);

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

  const retryMutation = useMutation({
    mutationFn: () => invoicesApi.retryChecks(id!),
    onSuccess: (updated) => {
      queryClient.setQueryData(['invoice', id], updated);
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      message.success('Đã chạy lại các bước kiểm tra xác minh ngoài.');
    },
  });

  const attachXmlMutation = useMutation({
    mutationFn: (file: File) => invoicesApi.attachXml(id!, file),
    onSuccess: (updated) => {
      queryClient.setQueryData(['invoice', id], updated);
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      message.success('Đã đính kèm XML gốc và hoàn tất kiểm toán 5 lớp.');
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
        message.success('Đã cập nhật khóa hóa đơn thủ công.');
      }
    },
  });

  const softDeleteMutation = useMutation({
    mutationFn: (reason: string) => invoicesApi.softDelete(id!, { reason }),
    onSuccess: () => {
      message.success('Đã xóa mềm hóa đơn.');
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      navigate('/invoices', { replace: true });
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
  const hasUnverifiedExternal = invoice.auditChecks.some((c) => c.status === 'UNVERIFIED_EXTERNAL');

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
      title: 'SHA-256 (Bất biến)',
      dataIndex: 'sha256Hash',
      key: 'sha256Hash',
      render: (hash: string) => <Typography.Text code>{hash.slice(0, 20)}...</Typography.Text>,
    },
    {
      title: 'Thời gian tải lên (UTC+7)',
      dataIndex: 'uploadedAt',
      key: 'uploadedAt',
      width: 185,
      render: (ts: string) => formatDateTimeVn(ts),
    },
    {
      title: 'Tải xuống',
      key: 'download',
      width: 130,
      render: (_, record) => (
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
      ),
    },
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
          {canWrite && hasXml && (
            <Button
              type={hasUnverifiedExternal ? 'primary' : 'default'}
              icon={<ReloadOutlined />}
              loading={retryMutation.isPending}
              onClick={() => retryMutation.mutate()}
            >
              Thử lại kiểm tra (VietQR / CA)
            </Button>
          )}
          {canWrite && (
            <Button danger icon={<DeleteOutlined />} onClick={() => setDeleteModalOpen(true)}>
              Xóa mềm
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

      {/* Inline Attach XML for PENDING_XML / MANUAL_REVIEW without XML */}
      {canWrite && !hasXml && (
        <Card
          title={
            <Space>
              <CloudUploadOutlined />
              <span>Đính kèm tệp XML gốc để kiểm toán 5 lớp</span>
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

      {/* Manual Key Form for MANUAL_REVIEW (or PENDING_XML) */}
      {canWrite && invoice.auditStatus === 'MANUAL_REVIEW' && (
        <Card
          title={
            <Space>
              <EditOutlined />
              <span>Nhập khóa hóa đơn thủ công (PDF scan không đọc được chữ)</span>
            </Space>
          }
        >
          <Form<ManualKeyFormValues> form={manualForm} layout="vertical" onFinish={handleManualKeySubmit}>
            <Row gutter={16}>
              <Col xs={24} sm={12} md={6}>
                <Form.Item
                  label="MST người bán"
                  name="sellerTaxCode"
                  rules={[{ required: true, message: 'Vui lòng nhập MST người bán' }]}
                >
                  <Input placeholder="VD: 056169000243" />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={4}>
                <Form.Item
                  label="Mẫu số"
                  name="templateCode"
                  rules={[{ required: true, message: 'Nhập mẫu số' }]}
                >
                  <Input placeholder="VD: 1 hoặc 2" />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={6}>
                <Form.Item
                  label="Ký hiệu"
                  name="serialCode"
                  rules={[{ required: true, message: 'Nhập ký hiệu' }]}
                >
                  <Input placeholder="VD: C26MYY" />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={8}>
                <Form.Item
                  label="Số hóa đơn"
                  name="invoiceNumber"
                  rules={[{ required: true, message: 'Nhập số hóa đơn' }]}
                >
                  <Input placeholder="VD: 00000913" />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={6}>
                <Form.Item
                  label="Ngày lập hóa đơn"
                  name="issueDate"
                  rules={[{ required: true, message: 'Chọn ngày lập' }]}
                >
                  <DatePicker format="DD/MM/YYYY" style={{ width: '100%' }} />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={6}>
                <Form.Item
                  label="Tổng tiền thanh toán (VND)"
                  name="totalAmount"
                  rules={[{ required: true, message: 'Nhập tổng tiền' }]}
                >
                  <InputNumber<number> min={0} style={{ width: '100%' }} />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={6}>
                <Form.Item label="Tên người bán" name="sellerName">
                  <Input placeholder="Tên đơn vị bán hàng" />
                </Form.Item>
              </Col>
              <Col xs={24} sm={12} md={6}>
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
      )}

      {/* 5-Layer Audit Checks */}
      <Card
        title={
          <Space>
            <SafetyCertificateOutlined />
            <span>Kết quả Kiểm toán 5 Lớp &amp; Đối chiếu PDF</span>
          </Space>
        }
      >
        <Row gutter={[16, 16]}>
          {invoice.auditChecks.map((check) => {
            const details = parseDetailsObject(check.detailsJson);
            return (
              <Col xs={24} md={12} xl={8} key={check.id}>
                <Card
                  size="small"
                  style={{ height: '100%', borderColor: getCardBorderColor(check.status) }}
                  title={getAuditCheckLabel(check.checkCode)}
                  extra={<AuditCheckStatusBadge status={check.status} />}
                >
                  <Space direction="vertical" size="small" style={{ width: '100%' }}>
                    <Typography.Text>{check.message}</Typography.Text>
                    <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                      Kiểm tra lúc: {formatDateTimeVn(check.checkedAt)}
                    </Typography.Text>

                    {details && (
                      <div
                        style={{
                          background: '#fafafa',
                          padding: 8,
                          borderRadius: 6,
                          fontSize: 12,
                          maxHeight: 140,
                          overflowY: 'auto',
                        }}
                      >
                        {Object.entries(details).map(([k, v]) => (
                          <div key={k} style={{ wordBreak: 'break-word' }}>
                            <Typography.Text type="secondary">{k}: </Typography.Text>
                            <Typography.Text code style={{ fontSize: 11 }}>
                              {v}
                            </Typography.Text>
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

      {/* General Invoice Header Info */}
      <Card title="Thông tin chung hóa đơn">
        <Descriptions bordered size="small" column={{ xs: 1, sm: 2, lg: 3 }}>
          <Descriptions.Item label="Loại hóa đơn">{invoice.invoiceType || '—'}</Descriptions.Item>
          <Descriptions.Item label="Mẫu số / Ký hiệu / Số">
            {invoice.templateCode} / {invoice.serialCode} / {invoice.invoiceNumber}
          </Descriptions.Item>
          <Descriptions.Item label="Ngày lập">{formatDate(invoice.issueDate)}</Descriptions.Item>
          <Descriptions.Item label="Thời điểm ký (UTC+7)">{formatDateTimeVn(invoice.signingTime)}</Descriptions.Item>
          <Descriptions.Item label="Mã CQT (MCCQT)">{invoice.mccqt || '—'}</Descriptions.Item>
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

          <Descriptions.Item label="Tiền chưa thuế">
            {formatCurrency(invoice.totalBeforeTax, invoice.currencyCode)}
          </Descriptions.Item>
          <Descriptions.Item label="Chiết khấu">
            {formatCurrency(invoice.totalDiscount, invoice.currencyCode)}
          </Descriptions.Item>
          <Descriptions.Item label="Tiền thuế GTGT">
            {formatCurrency(invoice.totalVat, invoice.currencyCode)}
          </Descriptions.Item>
          <Descriptions.Item label="Tổng tiền thanh toán" span={3}>
            <Typography.Text strong style={{ fontSize: 16, color: '#1677ff' }}>
              {formatCurrency(invoice.totalAmount, invoice.currencyCode)}
            </Typography.Text>
          </Descriptions.Item>
        </Descriptions>
      </Card>

      {/* Line Items */}
      <Card title={`Chi tiết hàng hóa, dịch vụ (${invoice.items.length} dòng)`}>
        <Table<InvoiceItemDto>
          rowKey="id"
          columns={itemColumns}
          dataSource={invoice.items}
          pagination={false}
          size="small"
          scroll={{ x: 960 }}
          locale={{ emptyText: 'Chưa có dữ liệu chi tiết hàng hóa (cần tệp XML gốc)' }}
        />
      </Card>

      {/* Immutable Stored Files */}
      <Card title={`Tệp lưu trữ gốc (${invoice.files.length} tệp)`}>
        <Table<InvoiceFileDto>
          rowKey="id"
          columns={fileColumns}
          dataSource={invoice.files}
          pagination={false}
          size="small"
          scroll={{ x: 800 }}
        />
      </Card>

      <Modal
        title="Xác nhận xóa mềm hóa đơn"
        open={deleteModalOpen}
        okText="Xác nhận xóa mềm"
        okButtonProps={{ danger: true, loading: softDeleteMutation.isPending }}
        cancelText="Hủy"
        onOk={() => void handleConfirmDelete()}
        onCancel={() => {
          setDeleteModalOpen(false);
          deleteForm.resetFields();
        }}
      >
        <Form<SoftDeleteFormValues> form={deleteForm} layout="vertical">
          <Form.Item
            label="Lý do xóa mềm (bắt buộc)"
            name="reason"
            rules={[
              { required: true, message: 'Vui lòng nhập lý do xóa mềm' },
              { whitespace: true, message: 'Lý do không được để trống' },
            ]}
          >
            <Input.TextArea rows={3} placeholder="Nhập lý do xóa mềm hóa đơn..." />
          </Form.Item>
        </Form>
      </Modal>
    </Space>
  );
}
