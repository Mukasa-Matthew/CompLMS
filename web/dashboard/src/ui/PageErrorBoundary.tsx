import { Component, type ReactNode } from 'react';
import { RotateCw } from 'lucide-react';
import { Button } from './Button';
import { Alert } from './States';

type Props = { children: ReactNode; onReload?: () => void };

/**
 * Keeps a page failure from blanking the whole dashboard. The common cause is a deploy that
 * replaced the lazily loaded page chunks while this tab was open; reloading fetches the new ones.
 * Error details stay in the console: they are not useful to an administrator.
 */
export class PageErrorBoundary extends Component<Props, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  render() {
    if (!this.state.failed) return this.props.children;
    const reload = this.props.onReload ?? (() => window.location.reload());
    return (
      <div role="alert">
        <Alert
          tone="warning"
          title="This page could not be displayed"
          action={
            <Button size="sm" variant="secondary" onClick={reload}>
              <RotateCw aria-hidden="true" />
              Reload dashboard
            </Button>
          }
        >
          The dashboard may have been updated since this tab was opened. Reload to continue.
        </Alert>
      </div>
    );
  }
}
