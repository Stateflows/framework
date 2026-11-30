using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Stateflows.Common;

namespace Stateflows.Payloads
{
    internal class FieldsBuilder<TReturn> : IFieldsBuilder<TReturn> where TReturn : class
    {
        internal readonly Dictionary<string, FieldDefinition> Fields = new(StringComparer.Ordinal);
        private TReturn Self => (TReturn)(object)this;

        public TReturn AddField(string fieldName, FieldType fieldType, FieldBuildAction buildAction = null)
        {
            if (!Enum.IsDefined(fieldType)) throw new ArgumentOutOfRangeException(nameof(fieldType));
            var builder = new FieldBuilder();
            buildAction?.Invoke(builder);
            Fields.Add(fieldName, builder.Build(fieldName, fieldType, false));
            return Self;
        }

        public TReturn AddStructuredField(string fieldName, StructuredFieldBuildAction buildAction)
        {
            ArgumentNullException.ThrowIfNull(buildAction);
            var builder = new StructuredFieldBuilder();
            buildAction(builder);
            Fields.Add(fieldName, new FieldDefinition(fieldName, null, false, builder.Fields,
                builder.Validation, [], []));
            return Self;
        }

        public TReturn AddCollectionField(string fieldName, FieldType itemType, CollectionFieldBuildAction buildAction = null)
        {
            if (!Enum.IsDefined(itemType)) throw new ArgumentOutOfRangeException(nameof(itemType));
            var builder = new FieldBuilder();
            buildAction?.Invoke(builder);
            Fields.Add(fieldName, builder.Build(fieldName, itemType, true));
            return Self;
        }

        public TReturn AddCollectionField(string fieldName, StructuredCollectionFieldBuildAction buildAction)
        {
            ArgumentNullException.ThrowIfNull(buildAction);
            var builder = new StructuredCollectionFieldBuilder();
            buildAction(builder);
            Fields.Add(fieldName, new FieldDefinition(fieldName, null, true, builder.Fields,
                builder.Validation, [], []));
            return Self;
        }
    }

    internal sealed class PayloadBuilder : FieldsBuilder<IPayloadBuilder>, IPayloadBuilder;

    internal sealed class StructuredFieldBuilder : FieldsBuilder<IStructuredFieldBuilder>, IStructuredFieldBuilder
    {
        internal readonly List<ValidationAttribute> Validation = [];
        public IStructuredFieldBuilder AddValidation(ValidationAttribute attribute)
        {
            ArgumentNullException.ThrowIfNull(attribute);
            Validation.Add(attribute);
            return this;
        }
    }

    internal sealed class StructuredCollectionFieldBuilder : FieldsBuilder<IStructuredCollectionFieldBuilder>, IStructuredCollectionFieldBuilder
    {
        internal readonly List<ValidationAttribute> Validation = [];
        public IStructuredCollectionFieldBuilder AddValidation(ValidationAttribute attribute)
        {
            ArgumentNullException.ThrowIfNull(attribute);
            Validation.Add(attribute);
            return this;
        }
    }

    internal sealed class FieldBuilder : IFieldBuilder, ICollectionFieldBuilder
    {
        private readonly List<ValidationAttribute> validation = [];
        private readonly List<ValidationAttribute> itemValidation = [];
        private readonly HashSet<string> enumValues = new(StringComparer.Ordinal);

        public IFieldBuilder AddValidation(ValidationAttribute attribute)
        {
            ArgumentNullException.ThrowIfNull(attribute);
            validation.Add(attribute);
            return this;
        }
        ICollectionFieldBuilder ICollectionFieldBuilder.AddValidation(ValidationAttribute attribute)
        {
            AddValidation(attribute);
            return this;
        }
        public ICollectionFieldBuilder AddItemValidation(ValidationAttribute attribute)
        {
            ArgumentNullException.ThrowIfNull(attribute);
            itemValidation.Add(attribute);
            return this;
        }
        public IFieldBuilder AddEnumValues(params string[] values)
        {
            ArgumentNullException.ThrowIfNull(values);
            foreach (var value in values)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                if (!enumValues.Add(value)) throw new ArgumentException($"Enum value '{value}' is duplicated.");
            }
            return this;
        }
        ICollectionFieldBuilder ICollectionFieldBuilder.AddEnumValues(params string[] values)
        {
            AddEnumValues(values);
            return this;
        }
        internal FieldDefinition Build(string name, FieldType type, bool collection)
        {
            if (type != FieldType.Enum && enumValues.Count != 0)
                throw new ArgumentException($"Only enum fields can declare enum values: '{name}'.");
            return new(name, type, collection, new Dictionary<string, FieldDefinition>(), validation, itemValidation, enumValues);
        }
    }
}
