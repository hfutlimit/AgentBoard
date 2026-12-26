"""Persist the current document revision across sessions."""
from alembic import op
import sqlalchemy as sa

revision = "b341cba610da"
down_revision = "0f0e0d0c0b0a"
branch_labels = None
depends_on = None


def upgrade():
    columns = {c["name"] for c in sa.inspect(op.get_bind()).get_columns("documents")}
    for name in ("current_revision_id", "current_revision_number"):
        if name not in columns:
            op.add_column("documents", sa.Column(name, sa.Integer(), nullable=False, server_default="0"))
    # Legacy documents without snapshots start at zero. Never replace live text
    # with a historical snapshot: older PATCH clients could edit it separately.
    op.execute("""
        UPDATE documents SET
            current_revision_id = COALESCE((
                SELECT r.id FROM document_revisions r WHERE r.document_id = documents.id
                ORDER BY r.revision_number DESC LIMIT 1
            ), 0),
            current_revision_number = COALESCE((
                SELECT MAX(r.revision_number) FROM document_revisions r WHERE r.document_id = documents.id
            ), 0)
    """)


def downgrade():
    op.drop_column("documents", "current_revision_number")
    op.drop_column("documents", "current_revision_id")
