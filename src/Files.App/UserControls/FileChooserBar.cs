// Copyright (c) Files Community
// Licensed under the MIT License.

#if !DESKTOP_MACOS
using Files.App.Utils.FileChooser;
using Files.Platform.Linux.FileChooser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Files.App.UserControls
{
	/// <summary>
	/// The bottom bar of the file chooser window: file name (when saving), the caller's choices, the file type filter, and the
	/// Cancel and Open/Save buttons. Every text shown here comes from another process and is only ever displayed as plain text.
	/// </summary>
	internal sealed class FileChooserBar : UserControl
	{
		private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Visibility = Visibility.Collapsed };
		private TextBox? _nameBox;

		public FileChooserBar()
		{
			var request = PickerSession.Request;
			var root = new StackPanel { Spacing = 8, Padding = new Thickness(12, 8, 12, 4) };

			var heading = BuildHeading(request);
			if (heading is not null)
				root.Children.Add(heading);

			if (request.Kind is PortalChooserKind.SaveFile)
				root.Children.Add(BuildNameRow(request));

			var optionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
			foreach (var choice in request.Choices)
				optionsRow.Children.Add(BuildChoice(choice));
			if (request.Filters.Count > 0)
				optionsRow.Children.Add(BuildFilterBox(request));
			if (optionsRow.Children.Count > 0)
				root.Children.Add(optionsRow);

			root.Children.Add(BuildButtons());
			root.Children.Add(_status);

			Content = root;
			PickerSession.StatusChanged += OnStatusChanged;
			PickerSession.FileNameChanged += OnFileNameChanged;
			Unloaded += (_, _) =>
			{
				PickerSession.StatusChanged -= OnStatusChanged;
				PickerSession.FileNameChanged -= OnFileNameChanged;
			};
		}

		private static TextBlock? BuildHeading(PortalChooserRequest request)
		{
			if (request.AppId.Length == 0)
				return null;

			return new TextBlock
			{
				Text = Strings.FileChooserRequestedBy.GetLocalizedFormatResource(request.AppId),
				Opacity = 0.7,
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
		}

		private UIElement BuildNameRow(PortalChooserRequest request)
		{
			var row = new Grid { ColumnSpacing = 8 };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

			var label = new TextBlock { Text = Strings.FileChooserNameLabel.GetLocalizedResource(), VerticalAlignment = VerticalAlignment.Center };
			_nameBox = new TextBox { Text = request.CurrentName, MaxLength = PortalRequestSafety.MaxFileNameBytes, HorizontalAlignment = HorizontalAlignment.Stretch };
			_nameBox.TextChanged += (_, _) => PickerSession.FileName = _nameBox.Text;
			_nameBox.KeyDown += async (_, e) =>
			{
				if (e.Key == VirtualKey.Enter)
				{
					e.Handled = true;
					await PickerSession.AcceptAsync();
				}
			};
			Grid.SetColumn(_nameBox, 1);
			row.Children.Add(label);
			row.Children.Add(_nameBox);
			return row;
		}

		private static UIElement BuildChoice(PortalChoice choice)
		{
			if (choice.IsBoolean)
			{
				var box = new CheckBox { Content = choice.Label, IsChecked = string.Equals(choice.Initial, "true", StringComparison.OrdinalIgnoreCase), MinWidth = 0 };
				box.Click += (_, _) => PickerSession.SetChoice(choice.Id, box.IsChecked == true ? "true" : "false");
				return box;
			}

			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			panel.Children.Add(new TextBlock { Text = choice.Label, VerticalAlignment = VerticalAlignment.Center });
			var combo = new ComboBox { MinWidth = 160 };
			foreach (var option in choice.Options)
				combo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Id });

			var selected = choice.Options.ToList().FindIndex(option => option.Id == choice.Initial);
			combo.SelectedIndex = selected >= 0 ? selected : 0;
			combo.SelectionChanged += (_, _) =>
			{
				if (combo.SelectedItem is ComboBoxItem { Tag: string id })
					PickerSession.SetChoice(choice.Id, id);
			};
			panel.Children.Add(combo);
			return panel;
		}

		private static UIElement BuildFilterBox(PortalChooserRequest request)
		{
			var combo = new ComboBox { MinWidth = 200 };
			foreach (var filter in request.Filters)
				combo.Items.Add(new ComboBoxItem { Content = filter.Name });

			combo.SelectedIndex = request.CurrentFilterIndex >= 0 && request.CurrentFilterIndex < request.Filters.Count ? request.CurrentFilterIndex : 0;
			combo.SelectionChanged += (_, _) =>
			{
				if (combo.SelectedIndex >= 0)
					PickerSession.SetFilter(combo.SelectedIndex);
			};
			return combo;
		}

		private UIElement BuildButtons()
		{
			var cancel = new Button { Content = Strings.Cancel.GetLocalizedResource(), MinWidth = 96 };
			cancel.Click += (_, _) => PickerSession.Cancel();

			var accept = new Button { Content = PickerSession.GetAcceptLabel(), MinWidth = 96 };
			if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accentStyle)
				accept.Style = accentStyle;
			accept.Click += async (_, _) => await PickerSession.AcceptAsync();

			return new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 8,
				HorizontalAlignment = HorizontalAlignment.Right,
				Children = { cancel, accept },
			};
		}

		private void OnStatusChanged(string? text)
		{
			DispatcherQueue.TryEnqueue(() =>
			{
				_status.Text = text ?? string.Empty;
				_status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
			});
		}

		private void OnFileNameChanged(string name)
		{
			DispatcherQueue.TryEnqueue(() =>
			{
				if (_nameBox is not null && _nameBox.Text != name)
					_nameBox.Text = name;
			});
		}
	}
}
#endif
