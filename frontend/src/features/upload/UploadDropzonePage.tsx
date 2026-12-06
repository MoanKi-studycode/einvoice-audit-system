import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircleOutlined,
  CloudUploadOutlined,
  DeleteOutlined,
  ExclamationCircleOutlined,
  FileTextOutlined,
  InboxOutlined,
  StopOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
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
import { invoicesApi } from '../../api/endpoints/invoices';
import { AuditStatusBadge } from '../../components/StatusBadge';
import type {
  BatchUploadResponse,
  InvoiceDirection,
  ProcessedFileItemDto,
  RejectedFileItemDto,
  SkippedDuplicateItemDto,
} from '../../types';
import {
  translateUploadRejectedFile,
  translateUploadWarning,
} from '../../utils/auditMessageTranslator';

const { Dragger } = Upload;

function translateOutcome(outcome: string): { label: string; color: string } {
  switch (outcome) {
    case 'CREATED_OR_PAIRED':
      return { label: 'Đã tạo / Ghép cặp XML', color: 'green' };
    case 'PAIRED_WITH_XML':
      return { label: 'Đã ghép cặp PDF ↔ XML', color: 'blue' };
    case 'PAIRED_WITH_PDF':
      return { label: 'Đã đính kèm PDF', color: 'cyan' };
    case 'CREATED_PENDING_XML':
      return { label: 'Tạo mới (Chờ XML)', color: 'processing' };
    case 'CREATED_MANUAL_REVIEW':
      return { label: 'PDF scan (Nhập thủ công)', color: 'purple' };
    default:
      return { label: outcome, color: 'default' };
  }
}

export function UploadDropzonePage() {
  const queryClient = useQueryClient();
  const [direction, setDirection] = useState<InvoiceDirection>('INPUT');
  const [fileList, setFileList] = useState<UploadFile[]>([]);
  const [result, setResult] = useState<BatchUploadResponse | null>(null);

  const uploadMutation = useMutation({
    mutationFn: async () => {
      const rawFiles = fileList
        .map((f) => f.originFileObj)
        .filter((f): f is NonNullable<UploadFile['originFileObj']> => Boolean(f));
      if (rawFiles.length === 0) {
        throw new Error('Vui lòng chọn ít nhất một tệp (.xml, .pdf hoặc .zip).');
      }
      return invoicesApi.uploadBatch(rawFiles, direction);
    },
    onSuccess: (data) => {
      setResult(data);
      setFileList([]);
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      message.success(`Đã xử lý ${data.totalFilesReceived} tệp tải lên.`);
    },
  });

  const processedColumns: ColumnsType<ProcessedFileItemDto> = [
    {
      title: 'Tên tệp',
      dataIndex: 'filename',
      key: 'filename',
      render: (name: string) => (
        <Space>
          <FileTextOutlined />
          <Typography.Text strong>{name}</Typography.Text>
        </Space>
      ),
    },
    {
      title: 'Kết quả xử lý',
      dataIndex: 'outcome',
      key: 'outcome',
      render: (outcome: string) => {
        const info = translateOutcome(outcome);
        return <Tag color={info.color}>{info.label}</Tag>;
      },
    },
    {
      title: 'Trạng thái kiểm toán',
      dataIndex: 'auditStatus',
      key: 'auditStatus',
      render: (status) => <AuditStatusBadge status={status} />,
    },
    {
      title: 'Cảnh báo / Ghi chú',
      dataIndex: 'warnings',
      key: 'warnings',
      render: (warnings: string[]) =>
        warnings.length === 0 ? (
          <Typography.Text type="secondary">Không có</Typography.Text>
        ) : (
          <Space direction="vertical" size={4}>
            {warnings.map((w, idx) => (
              <Tag key={idx} color="orange" style={{ whiteSpace: 'normal' }}>
                {translateUploadWarning(w)}
              </Tag>
            ))}
          </Space>
        ),
    },
    {
      title: 'Thao tác',
      key: 'action',
      width: 130,
      render: (_, record) => (
        <Link to={`/invoices/${record.invoiceId}`}>
          <Button type="link" size="small">
            Xem hóa đơn
          </Button>
        </Link>
      ),
    },
  ];

  const duplicateColumns: ColumnsType<SkippedDuplicateItemDto> = [
    { title: 'Tên tệp', dataIndex: 'filename', key: 'filename' },
    {
      title: 'Trạng thái',
      dataIndex: 'outcome',
      key: 'outcome',
      render: () => <Tag color="default">Đã tồn tại (Bỏ qua theo SHA-256)</Tag>,
    },
    {
      title: 'SHA-256',
      dataIndex: 'sha256Hash',
      key: 'sha256Hash',
      render: (hash: string) => <Typography.Text code>{hash.slice(0, 16)}...</Typography.Text>,
    },
    {
      title: 'Hóa đơn hiện hữu',
      key: 'invoiceId',
      render: (_, record) => (
        <Link to={`/invoices/${record.invoiceId}`}>
          <Button type="link" size="small">
            Mở hóa đơn
          </Button>
        </Link>
      ),
    },
  ];

  const rejectedColumns: ColumnsType<RejectedFileItemDto> = [
    { title: 'Tên tệp', dataIndex: 'filename', key: 'filename' },
    {
      title: 'Loại lỗi',
      dataIndex: 'errorCode',
      key: 'errorCode',
      render: (code: string, record) => {
        const translated = translateUploadRejectedFile(record);
        return (
          <Space size={4} wrap>
            <Tag color="error">{translated.codeLabel}</Tag>
            {translated.codeLabel !== code && (
              <Typography.Text type="secondary" code style={{ fontSize: 11 }}>
                {code}
              </Typography.Text>
            )}
          </Space>
        );
      },
    },
    {
      title: 'Lý do từ chối',
      dataIndex: 'reason',
      key: 'reason',
      render: (_, record) => translateUploadRejectedFile(record).message,
    },
  ];

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card
        title="Tải lên & Kiểm tra Hóa đơn Điện tử (.xml, .pdf, .zip)"
        extra={
          <Radio.Group
            value={direction}
            onChange={(e) => setDirection(e.target.value as InvoiceDirection)}
            optionType="button"
            buttonStyle="solid"
          >
            <Radio.Button value="INPUT">Hóa đơn Đầu vào (INPUT)</Radio.Button>
            <Radio.Button value="OUTPUT">Hóa đơn Đầu ra (OUTPUT)</Radio.Button>
          </Radio.Group>
        }
      >
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          <Alert
            type="info"
            showIcon
            message="Hệ thống tự động kiểm tra Magic Bytes, chống Zip Slip/Zip Bomb, tách nén ZIP, ghép cặp PDF ↔ XML và chạy đủ 5 lớp kiểm toán (Chữ ký số XMLDSig, Thời điểm ký, Chuỗi CA, Công thức thuế, Tra cứu MST VietQR)."
          />

          <Dragger
            multiple
            accept=".xml,.pdf,.zip"
            fileList={fileList}
            beforeUpload={() => false}
            onChange={({ fileList: nextList }) => setFileList(nextList)}
            onRemove={(file) => {
              setFileList((prev) => prev.filter((item) => item.uid !== file.uid));
            }}
          >
            <p className="ant-upload-drag-icon">
              <InboxOutlined />
            </p>
            <p className="ant-upload-text">Kéo thả tệp .xml, .pdf, .zip vào đây hoặc nhấn để chọn tệp</p>
            <p className="ant-upload-hint">
              Giới hạn tối đa 10 MB/tệp, 50 MB giải nén/ZIP và tối đa 200 tệp trong mỗi gói ZIP.
            </p>
          </Dragger>

          <Space>
            <Button
              type="primary"
              icon={<CloudUploadOutlined />}
              size="large"
              disabled={fileList.length === 0}
              loading={uploadMutation.isPending}
              onClick={() => uploadMutation.mutate()}
            >
              Tải lên &amp; Kiểm toán ({fileList.length} tệp)
            </Button>
            {fileList.length > 0 && (
              <Button
                icon={<DeleteOutlined />}
                size="large"
                disabled={uploadMutation.isPending}
                onClick={() => setFileList([])}
              >
                Xóa danh sách chọn
              </Button>
            )}
          </Space>
        </Space>
      </Card>

      {result && (
        <Card title="Kết quả xử lý theo lô">
          <Space direction="vertical" size="middle" style={{ width: '100%' }}>
            <Row gutter={16}>
              <Col xs={12} sm={6}>
                <Statistic title="Tổng tệp tiếp nhận" value={result.totalFilesReceived} />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Đã xử lý / Ghép cặp"
                  value={result.processed.length}
                  valueStyle={{ color: '#3f8600' }}
                  prefix={<CheckCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Trùng lặp (Bỏ qua)"
                  value={result.skippedDuplicates.length}
                  valueStyle={{ color: '#d48806' }}
                  prefix={<ExclamationCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Bị từ chối"
                  value={result.rejected.length}
                  valueStyle={{ color: '#cf1322' }}
                  prefix={<StopOutlined />}
                />
              </Col>
            </Row>

            <Tabs
              defaultActiveKey="processed"
              items={[
                {
                  key: 'processed',
                  label: `Đã xử lý (${result.processed.length})`,
                  children: (
                    <Table<ProcessedFileItemDto>
                      rowKey={(r, idx) => `${r.invoiceId}-${r.filename}-${idx}`}
                      columns={processedColumns}
                      dataSource={result.processed}
                      pagination={false}
                      size="small"
                    />
                  ),
                },
                {
                  key: 'duplicates',
                  label: `Trùng lặp (${result.skippedDuplicates.length})`,
                  children: (
                    <Table<SkippedDuplicateItemDto>
                      rowKey={(r, idx) => `${r.sha256Hash}-${idx}`}
                      columns={duplicateColumns}
                      dataSource={result.skippedDuplicates}
                      pagination={false}
                      size="small"
                    />
                  ),
                },
                {
                  key: 'rejected',
                  label: `Bị từ chối (${result.rejected.length})`,
                  children: (
                    <Table<RejectedFileItemDto>
                      rowKey={(r, idx) => `${r.filename}-${idx}`}
                      columns={rejectedColumns}
                      dataSource={result.rejected}
                      pagination={false}
                      size="small"
                    />
                  ),
                },
              ]}
            />
          </Space>
        </Card>
      )}
    </Space>
  );
}
