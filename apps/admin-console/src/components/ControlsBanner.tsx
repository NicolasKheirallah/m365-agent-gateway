import { Link } from 'react-router-dom';
import { ShieldError24Regular } from '@fluentui/react-icons';
import { activeControlSummary } from '../lib/emergencyControls';
import type { GatewayControlsView } from '../lib/types';
import { ContextBar } from './Primitives';

/**
 * Shown above every console page while a freeze, read-only mode, or disabled tool is active.
 * The status region stays mounted so that content inserted or changed later is announced.
 */
export function ControlsBanner({ controls }: { controls?: GatewayControlsView }) {
  const summary = controls ? activeControlSummary(controls) : [];
  return (
    <div role="status" aria-live="polite">
      {controls && summary.length > 0 && (
        <div className="content-alert">
          <ContextBar
            tone={controls.frozen ? 'danger' : 'warning'}
            icon={<ShieldError24Regular />}
            label="Emergency controls are active"
            action={
              <Link to="/controls" className="text-link">
                Review emergency controls
              </Link>
            }
          >
            <strong>Emergency controls are active.</strong> {summary.join(' ')}
          </ContextBar>
        </div>
      )}
    </div>
  );
}
