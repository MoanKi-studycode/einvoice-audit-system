import type { ReactNode } from 'react';
import { CheckCircleFilled } from '@ant-design/icons';
import { App } from 'antd';
import { ActionImpact, DangerModalTitle } from '../components/ActionImpact';

interface ConfirmOptions {
  title: string;
  target: ReactNode;
  consequences: ReactNode[];
  okText: string;
  onConfirm: () => Promise<unknown>;
}

export function useConfirmDialogs() {
  const { modal } = App.useApp();

  const confirmDanger = ({ title, target, consequences, okText, onConfirm }: ConfirmOptions) =>
    modal.confirm({
      title: <DangerModalTitle>{title}</DangerModalTitle>,
      icon: null,
      width: 520,
      content: <ActionImpact tone="danger" target={target} consequences={consequences} />,
      okText,
      okButtonProps: { danger: true },
      cancelText: 'Hủy',
      autoFocusButton: 'cancel',
      onOk: () => onConfirm().catch(() => undefined),
    });

  const confirmSafe = ({ title, target, consequences, okText, onConfirm }: ConfirmOptions) =>
    modal.confirm({
      title,
      icon: <CheckCircleFilled style={{ color: '#1677ff' }} />,
      width: 520,
      content: <ActionImpact tone="safe" target={target} consequences={consequences} />,
      okText,
      okButtonProps: { type: 'primary' },
      cancelText: 'Hủy',
      onOk: () => onConfirm().catch(() => undefined),
    });

  return { confirmDanger, confirmSafe };
}
