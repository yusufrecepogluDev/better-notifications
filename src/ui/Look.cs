using System;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace BetterNotifications.Ui
{
    /// <summary>Colours and control styles of the settings window, in a light and a dark version.</summary>
    static class Look
    {
        // key, light, dark
        static readonly string[,] Colors =
        {
            { "Window", "#F5F5F7", "#1E1E20" }, { "SideBack", "#E8E8EC", "#29292C" }, { "SideLine", "#DADADF", "#101011" },
            { "Group", "#FFFFFF", "#2A2A2D" }, { "GroupLine", "#E4E4E9", "#37373B" }, { "Press", "#F0F0F3", "#333337" },
            { "Text", "#1D1D1F", "#F2F2F4" }, { "Soft", "#626268", "#A0A0A7" }, { "Faint", "#7C7C84", "#8A8A92" },
            { "Off", "#C2C2C9", "#5C5C62" }, { "Field", "#FFFFFF", "#1F1F21" }, { "FieldLine", "#CFCFD6", "#47474C" },
            { "Button", "#FFFFFF", "#4A4A4F" }, { "Menu", "#FBFBFC", "#2E2E32" }, { "Accent", "#0A6FE8", "#0A74EA" },
        };

        public static bool IsDark(string theme)
        {
            if (theme == "light") return false;
            if (theme == "dark") return true;
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch { return false; }
        }

        public static ResourceDictionary Resources(bool dark)
        {
            var d = (ResourceDictionary)XamlReader.Parse(Styles);
            for (int i = 0; i < Colors.GetLength(0); i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Colors[i, dark ? 2 : 1]));
                b.Freeze();
                d[Colors[i, 0]] = b;
            }
            return d;
        }

        const string Styles = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

<Style x:Key='Focus'><Setter Property='Control.Template'><Setter.Value><ControlTemplate>
  <Border Margin='-3' CornerRadius='8' BorderThickness='3' BorderBrush='{DynamicResource Accent}' Opacity='.45'/></ControlTemplate></Setter.Value></Setter></Style>

<Style TargetType='ToolTip'><Setter Property='FontSize' Value='12'/></Style>

<!-- Switch -->
<Style TargetType='CheckBox'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='VerticalAlignment' Value='Center'/><Setter Property='Focusable' Value='True'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
    <Grid Width='40' Height='24' Background='Transparent'>
      <Border CornerRadius='12' Background='{DynamicResource Off}'/>
      <Border x:Name='on' CornerRadius='12' Background='{DynamicResource Accent}' Opacity='0'/>
      <Border x:Name='knob' Width='20' Height='20' CornerRadius='10' Background='White' HorizontalAlignment='Left' Margin='2,0,18,0'>
        <Border.Effect><DropShadowEffect BlurRadius='3' ShadowDepth='1' Direction='270' Opacity='.28'/></Border.Effect></Border>
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='knob' Property='Margin' Value='18,0,2,0'/><Setter TargetName='on' Property='Opacity' Value='1'/></Trigger>
      <EventTrigger RoutedEvent='ToggleButton.Checked'><BeginStoryboard><Storyboard FillBehavior='Stop'>
        <ThicknessAnimation Storyboard.TargetName='knob' Storyboard.TargetProperty='Margin' From='2,0,18,0' To='18,0,2,0' Duration='0:0:0.16'><ThicknessAnimation.EasingFunction><CubicEase/></ThicknessAnimation.EasingFunction></ThicknessAnimation>
        <DoubleAnimation Storyboard.TargetName='on' Storyboard.TargetProperty='Opacity' From='0' To='1' Duration='0:0:0.16'/></Storyboard></BeginStoryboard></EventTrigger>
      <EventTrigger RoutedEvent='ToggleButton.Unchecked'><BeginStoryboard><Storyboard FillBehavior='Stop'>
        <ThicknessAnimation Storyboard.TargetName='knob' Storyboard.TargetProperty='Margin' From='18,0,2,0' To='2,0,18,0' Duration='0:0:0.16'><ThicknessAnimation.EasingFunction><CubicEase/></ThicknessAnimation.EasingFunction></ThicknessAnimation>
        <DoubleAnimation Storyboard.TargetName='on' Storyboard.TargetProperty='Opacity' From='1' To='0' Duration='0:0:0.16'/></Storyboard></BeginStoryboard></EventTrigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Push button -->
<Style TargetType='Button'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='VerticalAlignment' Value='Center'/>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='FontSize' Value='13'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Grid><Border x:Name='b' Background='{DynamicResource Button}' BorderBrush='{DynamicResource FieldLine}' BorderThickness='1' CornerRadius='6'/>
      <ContentPresenter Margin='12,4,12,5' HorizontalAlignment='Center' VerticalAlignment='Center'/></Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Off}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- A whole row that opens something -->
<Style x:Key='RowButton' TargetType='Button'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Border x:Name='b' Background='Transparent' CornerRadius='9'><ContentPresenter/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Press}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='Bare' TargetType='Button'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border Background='Transparent'><ContentPresenter/></Border></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Minimize, maximize, close -->
<Style x:Key='Caption' TargetType='Button'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='Focusable' Value='False'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Border x:Name='b' Background='Transparent' Width='46' Height='32'><TextBlock Text='{TemplateBinding Content}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#28808088'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='#48808088'/></Trigger>
      <MultiTrigger><MultiTrigger.Conditions><Condition Property='IsMouseOver' Value='True'/><Condition Property='Tag' Value='close'/></MultiTrigger.Conditions>
        <Setter TargetName='b' Property='Background' Value='#C42B1C'/><Setter Property='Foreground' Value='White'/></MultiTrigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Sidebar item -->
<Style x:Key='Side' TargetType='RadioButton'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='FontSize' Value='13.5'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
    <Border x:Name='b' Background='Transparent' CornerRadius='7' Height='34' Margin='0,0,0,2' Padding='7,0'><ContentPresenter VerticalAlignment='Center'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/><Setter Property='Foreground' Value='White'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Position picker: a small screen with the card in its place -->
<Style x:Key='Spot' TargetType='RadioButton'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
    <Border x:Name='b' Width='58' Height='36' CornerRadius='6' Background='{DynamicResource Press}' BorderBrush='{DynamicResource FieldLine}' BorderThickness='1.5' Margin='3'>
      <Border x:Name='c' Width='20' Height='7' CornerRadius='2.5' Margin='4' Background='{DynamicResource Faint}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/><Setter TargetName='c' Property='Background' Value='{DynamicResource Accent}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Pop-up menu -->
<Style TargetType='ComboBoxItem'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
    <Border x:Name='b' Background='Transparent' CornerRadius='5' Padding='6,5,14,6'>
      <StackPanel Orientation='Horizontal'><TextBlock x:Name='tick' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Width='18' VerticalAlignment='Center' Opacity='0'/><ContentPresenter/></StackPanel></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsSelected' Value='True'><Setter TargetName='tick' Property='Opacity' Value='1'/></Trigger>
      <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Accent}'/><Setter Property='Foreground' Value='White'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>
<Style TargetType='ComboBox'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='VerticalAlignment' Value='Center'/><Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='MaxDropDownHeight' Value='500'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
    <Grid>
      <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
        <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border x:Name='b' Background='Transparent' CornerRadius='6'/>
          <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Press}'/></Trigger></ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template></ToggleButton>
      <StackPanel Orientation='Horizontal' IsHitTestVisible='False' HorizontalAlignment='Right' Margin='10,4,4,5'>
        <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' VerticalAlignment='Center'/>
        <Path Data='M1,5 L4.5,1.5 8,5 M1,9 L4.5,12.5 8,9' Stroke='{DynamicResource Soft}' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Margin='9,1,4,0' VerticalAlignment='Center'/></StackPanel>
      <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
        <Border Margin='12,2,12,14' Background='{DynamicResource Menu}' BorderBrush='{DynamicResource FieldLine}' BorderThickness='1' CornerRadius='8' Padding='5'>
          <Border.Effect><DropShadowEffect BlurRadius='14' ShadowDepth='4' Direction='270' Opacity='.22'/></Border.Effect>
          <ScrollViewer MaxHeight='{TemplateBinding MaxDropDownHeight}' VerticalScrollBarVisibility='Auto'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer></Border></Popup>
    </Grid></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Text field -->
<Style TargetType='TextBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='CaretBrush' Value='{DynamicResource Text}'/><Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
    <Grid><Border x:Name='ring' Margin='-3' CornerRadius='9' BorderThickness='3' BorderBrush='{DynamicResource Accent}' Opacity='0'/>
      <Border Background='{DynamicResource Field}' BorderBrush='{DynamicResource FieldLine}' BorderThickness='1' CornerRadius='6' Padding='6,4,6,5'><ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/></Border></Grid>
    <ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='Opacity' Value='.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style TargetType='PasswordBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/><Setter Property='CaretBrush' Value='{DynamicResource Text}'/><Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='PasswordBox'>
    <Grid><Border x:Name='ring' Margin='-3' CornerRadius='9' BorderThickness='3' BorderBrush='{DynamicResource Accent}' Opacity='0'/>
      <Border Background='{DynamicResource Field}' BorderBrush='{DynamicResource FieldLine}' BorderThickness='1' CornerRadius='6' Padding='6,4,6,5'><ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/></Border></Grid>
    <ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='Opacity' Value='.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Slider -->
<Style TargetType='Slider'>
  <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='VerticalAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>
    <Grid Height='22' Background='Transparent'><Border Height='4' CornerRadius='2' Background='{DynamicResource Off}'/>
      <Track x:Name='PART_Track'>
        <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'><Border Height='4' CornerRadius='2' Background='{DynamicResource Accent}' Margin='0,0,-4,0'/></Border></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
        <Track.Thumb><Thumb Focusable='False'><Thumb.Template><ControlTemplate TargetType='Thumb'><Border Width='18' Height='18' CornerRadius='9' Background='White' BorderBrush='#22000000' BorderThickness='.5'>
          <Border.Effect><DropShadowEffect BlurRadius='3' ShadowDepth='1' Direction='270' Opacity='.3'/></Border.Effect></Border></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
      </Track></Grid></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- Thin scroll bar that does not take layout attention -->
<Style TargetType='ScrollBar'>
  <Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
    <Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
      <Border Background='{DynamicResource Faint}' CornerRadius='3' Margin='2,3'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter>
</Style>

<!-- The bar lies over the page, so pages do not shift when it appears -->
<Style x:Key='Page' TargetType='ScrollViewer'>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollViewer'>
    <Grid><ScrollContentPresenter/>
      <ScrollBar x:Name='PART_VerticalScrollBar' HorizontalAlignment='Right' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}' Value='{Binding VerticalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}'/></Grid></ControlTemplate></Setter.Value></Setter>
</Style>
</ResourceDictionary>";
    }
}
