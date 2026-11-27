using UnityEngine.UI;

namespace Bunker.UI
{
    internal sealed class DossierColumnsLayout : HorizontalOrVerticalLayoutGroup
    {
        internal float stackBelow;
        private bool Stacked => rectTransform.rect.width < stackBelow;
        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            CalcAlongAxis(0, Stacked);
        }

        public override void CalculateLayoutInputVertical() => CalcAlongAxis(1, Stacked);
        public override void SetLayoutHorizontal() => SetChildrenAlongAxis(0, Stacked);
        public override void SetLayoutVertical() => SetChildrenAlongAxis(1, Stacked);
    }
}
